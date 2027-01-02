using SignWeave.Templating;
using System.Text;
using Scriban.Runtime;
using SignWeave.Core.IR;

namespace SignWeave.Generators.DotNet.Emitters;

internal static class HubClientEmitter
{
    public static EmittedFile Emit(Model model, GeneratorOptions options)
    {
        var body = BuildBody(model);
        var template = TemplateLoader.Load("hub_clients");

        var ctx = TemplateContexts.Create();
        var so = new ScriptObject();
        so["banner"] = options.EmitBanner;
        so["generator_version"] = options.GeneratorVersion;
        so["root_namespace"] = options.RootNamespace;
        so["body"] = body;
        ctx.PushGlobal(so);

        return new EmittedFile("Hubs/HubClients.cs", template.Render(ctx));
    }

    private static string BuildBody(Model model)
    {
        var sb = new StringBuilder();
        var typeNames = TypeNameResolver.For(model);
        var unions = PolymorphicBases(model);
        ObsoleteRendering.AppendPragmaSuppression(sb, model);
        foreach (var hub in model.Hubs)
        {
            AppendInterface(sb, hub, typeNames);
            AppendClass(sb, hub, typeNames, unions);
        }
        AppendHandlerSubscription(sb);
        if (PassesPolymorphicArguments(model, unions))
            AppendDeclaredArgument(sb);
        return sb.ToString();
    }

    private static void AppendInterface(StringBuilder sb, HubContract hub, TypeNameResolver typeNames)
    {
        // What connecting and invoking require (#46): the server refuses before a connection
        // exists, with the negotiation's status, and a call per invocation.
        if (hub.Authorization is { } connecting)
        {
            DocComment.Append(sb, $"Connecting requires {connecting.Describe()}. Without a valid token (AccessTokenProvider) the server refuses the connection: "
                + "StartAsync, or the first call, throws an HttpRequestException whose StatusCode is 401, or 403 for a user that fails a requirement.", indent: "");
        }
        sb.Append("public interface I").Append(hub.Name).AppendLine("HubClient : global::System.IAsyncDisposable");
        sb.AppendLine("{");

        foreach (var method in hub.ServerMethods)
        {
            var invoking = method.Authorization is { } required && !required.SameAs(hub.Authorization)
                ? $"Requires {required.Describe()}: the server refuses a call of a user that fails it with a HubException; the connection stays open."
                : null;
            DocComment.Append(sb, WithRenameNote(hub, method, string.IsNullOrWhiteSpace(method.XmlDoc) ? invoking : invoking is null ? method.XmlDoc : method.XmlDoc.TrimEnd() + " " + invoking, isEvent: false), indent: "    ");
            ObsoleteRendering.AppendAttribute(sb, method.Obsolete, indent: "    ");
            sb.Append("    ").Append(BuildServerMethodReturnType(method, typeNames)).Append(' ').Append(MethodName(hub, method)).Append('(');
            sb.Append(BuildHubParameterList(method, typeNames, includeCancellationToken: true));
            sb.AppendLine(");");
        }

        if (hub.ServerMethods.Count > 0 && hub.ReceiverMethods.Count > 0)
            sb.AppendLine();

        foreach (var method in hub.ReceiverMethods)
        {
            DocComment.Append(sb, WithRenameNote(hub, method, method.XmlDoc, isEvent: true), indent: "    ");
            ObsoleteRendering.AppendAttribute(sb, method.Obsolete, indent: "    ");
            sb.Append("    global::System.IDisposable ").Append(EventName(hub, method)).Append('(').Append(BuildReceiverHandlerType(method, typeNames)).AppendLine(" handler);");
        }

        sb.AppendLine();
        sb.AppendLine("    global::Microsoft.AspNetCore.SignalR.Client.HubConnectionState State { get; }");
        sb.AppendLine("    string? ConnectionId { get; }");
        sb.AppendLine("    global::System.Threading.Tasks.Task StartAsync(global::System.Threading.CancellationToken ct = default);");
        sb.AppendLine("    global::System.Threading.Tasks.Task StopAsync(global::System.Threading.CancellationToken ct = default);");
        sb.AppendLine("    global::System.Threading.Tasks.Task RestartAsync(global::System.Threading.CancellationToken ct = default);");
        sb.AppendLine("    global::System.IDisposable OnReconnecting(global::System.Func<global::System.Exception?, global::System.Threading.Tasks.Task> handler);");
        sb.AppendLine("    global::System.IDisposable OnReconnected(global::System.Func<string?, global::System.Threading.Tasks.Task> handler);");
        sb.AppendLine("    global::System.IDisposable OnClosed(global::System.Func<global::System.Exception?, global::System.Threading.Tasks.Task> handler);");

        sb.AppendLine("}").AppendLine();
    }

    private static void AppendClass(StringBuilder sb, HubContract hub, TypeNameResolver typeNames, HashSet<string> unions)
    {
        sb.Append("public sealed class ").Append(hub.Name).Append("HubClient : I").Append(hub.Name).Append("HubClient, global::System.IAsyncDisposable").AppendLine();
        sb.AppendLine("{");
        sb.AppendLine("    private readonly global::Microsoft.AspNetCore.SignalR.Client.HubConnection _connection;");
        sb.AppendLine("    private readonly global::System.Threading.SemaphoreSlim _connectGate = new global::System.Threading.SemaphoreSlim(1, 1);");
        sb.AppendLine("    private readonly global::System.Threading.CancellationTokenSource _disposing = new global::System.Threading.CancellationTokenSource();");
        sb.AppendLine("    private int _disposed;");
        sb.AppendLine();
        sb.Append("    public ").Append(hub.Name).AppendLine("HubClient(global::Microsoft.AspNetCore.SignalR.Client.HubConnection connection)");
        sb.AppendLine("    {");
        sb.AppendLine("        _connection = connection;");
        sb.AppendLine("    }");
        sb.AppendLine();

        sb.AppendLine("    public global::Microsoft.AspNetCore.SignalR.Client.HubConnectionState State => _connection.State;");
        sb.AppendLine("    public string? ConnectionId => _connection.ConnectionId;");
        sb.AppendLine();
        sb.AppendLine("    public global::System.Threading.Tasks.Task StartAsync(global::System.Threading.CancellationToken ct = default) => EnsureStartedAsync(ct);");
        sb.AppendLine();
        sb.AppendLine("    public async global::System.Threading.Tasks.Task StopAsync(global::System.Threading.CancellationToken ct = default)");
        sb.AppendLine("    {");
        sb.AppendLine("        if (_disposed != 0) throw new global::System.ObjectDisposedException(GetType().FullName);");
        sb.AppendLine("        if (_connection.State == global::Microsoft.AspNetCore.SignalR.Client.HubConnectionState.Disconnected) return;");
        sb.AppendLine("        await _connection.StopAsync(ct).ConfigureAwait(false);");
        sb.AppendLine("    }");
        sb.AppendLine();
        sb.AppendLine("    public async global::System.Threading.Tasks.Task RestartAsync(global::System.Threading.CancellationToken ct = default)");
        sb.AppendLine("    {");
        sb.AppendLine("        if (_disposed != 0) throw new global::System.ObjectDisposedException(GetType().FullName);");
        sb.AppendLine("        await _connectGate.WaitAsync(ct).ConfigureAwait(false);");
        sb.AppendLine("        try");
        sb.AppendLine("        {");
        sb.AppendLine("            if (_disposed != 0) throw new global::System.ObjectDisposedException(GetType().FullName);");
        sb.AppendLine("            if (_connection.State != global::Microsoft.AspNetCore.SignalR.Client.HubConnectionState.Disconnected)");
        sb.AppendLine("                await _connection.StopAsync(ct).ConfigureAwait(false);");
        sb.AppendLine("            await StartConnection(ct).ConfigureAwait(false);");
        sb.AppendLine("        }");
        sb.AppendLine("        finally { _connectGate.Release(); }");
        sb.AppendLine("    }");
        sb.AppendLine();
        sb.AppendLine("    public global::System.IDisposable OnReconnecting(global::System.Func<global::System.Exception?, global::System.Threading.Tasks.Task> handler)");
        sb.AppendLine("    {");
        sb.AppendLine("        _connection.Reconnecting += handler;");
        sb.AppendLine("        return new HandlerSubscription(() => _connection.Reconnecting -= handler);");
        sb.AppendLine("    }");
        sb.AppendLine();
        sb.AppendLine("    public global::System.IDisposable OnReconnected(global::System.Func<string?, global::System.Threading.Tasks.Task> handler)");
        sb.AppendLine("    {");
        sb.AppendLine("        _connection.Reconnected += handler;");
        sb.AppendLine("        return new HandlerSubscription(() => _connection.Reconnected -= handler);");
        sb.AppendLine("    }");
        sb.AppendLine();
        sb.AppendLine("    public global::System.IDisposable OnClosed(global::System.Func<global::System.Exception?, global::System.Threading.Tasks.Task> handler)");
        sb.AppendLine("    {");
        sb.AppendLine("        _connection.Closed += handler;");
        sb.AppendLine("        return new HandlerSubscription(() => _connection.Closed -= handler);");
        sb.AppendLine("    }");
        sb.AppendLine();
        sb.AppendLine("    public async global::System.Threading.Tasks.ValueTask DisposeAsync()");
        sb.AppendLine("    {");
        sb.AppendLine("        if (global::System.Threading.Interlocked.Exchange(ref _disposed, 1) != 0) return;");
        // Before the wait for the gate, which a start under way holds (#410). It throws what a
        // callback threw that the application registered on the token: after the disposal, not in its place.
        sb.AppendLine("        try { _disposing.Cancel(); } // ends a start that is under way");
        sb.AppendLine("        finally");
        sb.AppendLine("        {");
        sb.AppendLine("            await _connectGate.WaitAsync().ConfigureAwait(false);");
        sb.AppendLine("            try");
        sb.AppendLine("            {");
        sb.AppendLine("                if (_connection.State != global::Microsoft.AspNetCore.SignalR.Client.HubConnectionState.Disconnected)");
        sb.AppendLine("                    await _connection.StopAsync().ConfigureAwait(false);");
        sb.AppendLine("                await _connection.DisposeAsync().ConfigureAwait(false);");
        sb.AppendLine("            }");
        // A caller that passed the check of _disposed just before can come to the gate behind this
        // (#416). Dispose would drop all of them but one, and their calls would never end; without
        // an AvailableWaitHandle, which nothing here asks for, the gate has nothing to dispose.
        sb.AppendLine("            finally { _connectGate.Release(); } // not disposed: whoever still waits gets it, throws and releases it");
        sb.AppendLine("            _disposing.Dispose();");
        sb.AppendLine("        }");
        sb.AppendLine("    }");
        sb.AppendLine();
        sb.AppendLine("    private async global::System.Threading.Tasks.Task EnsureStartedAsync(global::System.Threading.CancellationToken ct)");
        sb.AppendLine("    {");
        sb.AppendLine("        if (_disposed != 0) throw new global::System.ObjectDisposedException(GetType().FullName);");
        sb.AppendLine("        if (_connection.State == global::Microsoft.AspNetCore.SignalR.Client.HubConnectionState.Connected) return;");
        sb.AppendLine("        await _connectGate.WaitAsync(ct).ConfigureAwait(false);");
        sb.AppendLine("        try");
        sb.AppendLine("        {");
        sb.AppendLine("            if (_disposed != 0) throw new global::System.ObjectDisposedException(GetType().FullName);");
        sb.AppendLine("            if (_connection.State == global::Microsoft.AspNetCore.SignalR.Client.HubConnectionState.Disconnected)");
        sb.AppendLine("                await StartConnection(ct).ConfigureAwait(false);");
        sb.AppendLine("        }");
        sb.AppendLine("        finally { _connectGate.Release(); }");
        sb.AppendLine("    }");
        sb.AppendLine();
        AppendStartConnection(sb);

        foreach (var method in hub.ServerMethods)
        {
            // The implementation carries [Obsolete] too, so call sites typed as the
            // concrete client class (not just the interface) also get CS0618/CS0619.
            ObsoleteRendering.AppendAttribute(sb, method.Obsolete, indent: "    ");
            var names = new HubMethodNames(method);
            sb.Append("    public async ").Append(BuildServerMethodReturnType(method, typeNames)).Append(' ').Append(MethodName(hub, method)).Append('(');
            sb.Append(BuildHubParameterList(method, typeNames, includeCancellationToken: true));
            sb.AppendLine(")");
            sb.AppendLine("    {");
            sb.Append("        await ").Append(names.EnsureStarted).Append('(').Append(names.CancellationToken).AppendLine(").ConfigureAwait(false);");

            // An argument of a polymorphic declared type is passed so that the declared type writes
            // it (#67): the JSON hub protocol of SignalR.Client 8 writes every argument with its
            // runtime type, which leaves out the discriminator of a variant.
            var argList = method.Parameters.Count == 0 ? "" : ", " + string.Join(", ", method.Parameters.Select(p => Argument(p, typeNames, unions)));
            if (method.ReturnType is null)
                sb.Append("        await ").Append(names.Connection).Append(".InvokeAsync(\"").Append(method.InvocationName ?? method.Name).Append("\"").Append(argList)
                  .Append(", ").Append(names.CancellationToken).AppendLine(").ConfigureAwait(false);");
            else
                sb.Append("        return await ").Append(names.Connection).Append(".InvokeAsync<").Append(ResultType(method, method.ReturnType, typeNames)).Append(">(\"")
                  .Append(method.InvocationName ?? method.Name).Append("\"").Append(argList).Append(", ").Append(names.CancellationToken).AppendLine(").ConfigureAwait(false);");

            sb.AppendLine("    }");
            sb.AppendLine();
        }

        foreach (var method in hub.ReceiverMethods)
        {
            ObsoleteRendering.AppendAttribute(sb, method.Obsolete, indent: "    ");
            sb.Append("    public global::System.IDisposable ").Append(EventName(hub, method)).Append('(').Append(BuildReceiverHandlerType(method, typeNames)).AppendLine(" handler)");
            sb.AppendLine("    {");
            sb.Append("        var underlying = _connection.On");
            if (method.Parameters.Count > 0)
            {
                sb.Append('<');
                sb.Append(string.Join(", ", method.Parameters.Select(p => BuildParameterTypeWithNullability(p, typeNames))));
                sb.Append('>');
            }
            sb.Append("(\"").Append(method.InvocationName ?? method.Name).AppendLine("\", handler);");
            sb.AppendLine("        return new HandlerSubscription(underlying);");
            sb.AppendLine("    }");
            sb.AppendLine();
        }

        sb.AppendLine("}").AppendLine();
    }

    /// <summary>
    /// The one place that starts the connection, for a caller that holds the gate (#410): the
    /// disposal ends the start as the caller's token does. Each of the two is reported as itself,
    /// not as the linked token. SignalR asks for the access token without a cancellation token, so
    /// the façade reads <c>StartToken</c> for it. Neither name can be a hub method's or an event's,
    /// which end in <c>Async</c> or begin with <c>On</c>.
    /// </summary>
    private static void AppendStartConnection(StringBuilder sb)
    {
        sb.AppendLine("    // What ends the start that is under way, for the AccessTokenProvider of the options; none without a start.");
        sb.AppendLine("    internal global::System.Threading.CancellationToken StartToken { get; private set; }");
        sb.AppendLine();
        sb.AppendLine("    // Called by the holder of the gate. The caller's token ends the start, and so does DisposeAsync.");
        sb.AppendLine("    private async global::System.Threading.Tasks.Task StartConnection(global::System.Threading.CancellationToken ct)");
        sb.AppendLine("    {");
        sb.AppendLine("        using var start = global::System.Threading.CancellationTokenSource.CreateLinkedTokenSource(ct, _disposing.Token);");
        sb.AppendLine("        StartToken = start.Token;");
        sb.AppendLine("        try");
        sb.AppendLine("        {");
        sb.AppendLine("            await _connection.StartAsync(start.Token).ConfigureAwait(false);");
        sb.AppendLine("        }");
        // Any exception, here and below: SignalR reports a transport that was cut off with an
        // AggregateException, "Unable to connect to the server with any of the available transports".
        sb.AppendLine("        catch (global::System.Exception) when (ct.IsCancellationRequested)");
        sb.AppendLine("        {");
        // netstandard2.0 has no constructor of TaskCanceledException that takes a token.
        sb.AppendLine("            throw new global::System.Threading.Tasks.TaskCanceledException(global::System.Threading.Tasks.Task.FromCanceled(ct));");
        sb.AppendLine("        }");
        sb.AppendLine("        catch (global::System.Exception ex) when (_disposed != 0)");
        sb.AppendLine("        {");
        sb.AppendLine("            throw new global::System.ObjectDisposedException(GetType().FullName + \" was disposed while its connection was starting.\", ex);");
        sb.AppendLine("        }");
        sb.AppendLine("        finally { StartToken = default; }");
        sb.AppendLine("    }");
        sb.AppendLine();
    }

    /// <summary>A hub method's argument as it is passed to SignalR: a value of a polymorphic declared type wrapped (#67).</summary>
    private static string Argument(HubParameter parameter, TypeNameResolver typeNames, HashSet<string> unions)
    {
        var name = CSharpIdentifier.Escape(parameter.Name);
        if (parameter.Type is not NamedTypeRef named || !unions.Contains(named.Target.Value))
            return name;

        var declared = CSharpTypeRenderer.Render(parameter.Type, typeNames);
        return parameter.IsNullable
            ? $"({name} is null ? null : new DeclaredArgument<{declared}>({name}))"
            : $"new DeclaredArgument<{declared}>({name})";
    }

    /// <summary>The records that are the base of a polymorphic union, by id.</summary>
    private static HashSet<string> PolymorphicBases(Model model)
        => model.Types.OfType<UnionType>()
            .Select(u => u.Id.Value.EndsWith(":union", StringComparison.Ordinal) ? u.Id.Value[..^":union".Length] : u.Id.Value)
            .ToHashSet(StringComparer.Ordinal);

    /// <summary>Whether a hub method of the model passes an argument of a polymorphic declared type.</summary>
    private static bool PassesPolymorphicArguments(Model model, HashSet<string> unions)
        => model.Hubs.SelectMany(h => h.ServerMethods).SelectMany(m => m.Parameters)
            .Any(p => p.Type is NamedTypeRef named && unions.Contains(named.Target.Value));

    /// <summary>
    /// A value that the serializer writes with its declared type <c>T</c> whatever its runtime type
    /// is, with the discriminator of a polymorphic <c>T</c> (#67). The JSON hub protocol of
    /// SignalR.Client 8 serializes an argument with <c>GetType()</c>; for this wrapper that is the
    /// wrapper, whose converter writes the value as a <c>T</c>.
    /// </summary>
    private static void AppendDeclaredArgument(StringBuilder sb)
    {
        sb.AppendLine("/// <summary>A hub method's argument that is written as its declared type, so that a polymorphic type has its discriminator.</summary>");
        sb.AppendLine("[global::System.Text.Json.Serialization.JsonConverter(typeof(DeclaredArgumentConverterFactory))]");
        sb.AppendLine("internal sealed class DeclaredArgument<T>");
        sb.AppendLine("{");
        sb.AppendLine("    public DeclaredArgument(T value) { Value = value; }");
        sb.AppendLine("    public T Value { get; }");
        sb.AppendLine("}");
        sb.AppendLine();
        sb.AppendLine("internal sealed class DeclaredArgumentConverterFactory : global::System.Text.Json.Serialization.JsonConverterFactory");
        sb.AppendLine("{");
        sb.AppendLine("    public override bool CanConvert(global::System.Type typeToConvert)");
        sb.AppendLine("        => typeToConvert.IsGenericType && typeToConvert.GetGenericTypeDefinition() == typeof(DeclaredArgument<>);");
        sb.AppendLine();
        sb.AppendLine("    public override global::System.Text.Json.Serialization.JsonConverter CreateConverter(global::System.Type typeToConvert, global::System.Text.Json.JsonSerializerOptions options)");
        sb.AppendLine("        => (global::System.Text.Json.Serialization.JsonConverter)global::System.Activator.CreateInstance(typeof(DeclaredArgumentConverter<>).MakeGenericType(typeToConvert.GetGenericArguments()[0]))!;");
        sb.AppendLine("}");
        sb.AppendLine();
        sb.AppendLine("internal sealed class DeclaredArgumentConverter<T> : global::System.Text.Json.Serialization.JsonConverter<DeclaredArgument<T>>");
        sb.AppendLine("{");
        sb.AppendLine("    public override DeclaredArgument<T> Read(ref global::System.Text.Json.Utf8JsonReader reader, global::System.Type typeToConvert, global::System.Text.Json.JsonSerializerOptions options)");
        sb.AppendLine("        => new DeclaredArgument<T>(global::System.Text.Json.JsonSerializer.Deserialize<T>(ref reader, options)!);");
        sb.AppendLine();
        sb.AppendLine("    public override void Write(global::System.Text.Json.Utf8JsonWriter writer, DeclaredArgument<T> value, global::System.Text.Json.JsonSerializerOptions options)");
        sb.AppendLine("        => global::System.Text.Json.JsonSerializer.Serialize(writer, value.Value, options);");
        sb.AppendLine("}");
        sb.AppendLine();
    }

    private static void AppendHandlerSubscription(StringBuilder sb)
    {
        sb.AppendLine("internal sealed class HandlerSubscription : global::System.IDisposable");
        sb.AppendLine("{");
        sb.AppendLine("    private global::System.Action? _detach;");
        sb.AppendLine("    public HandlerSubscription(global::System.Action detach) { _detach = detach; }");
        sb.AppendLine("    public HandlerSubscription(global::System.IDisposable underlying) : this(underlying.Dispose) { }");
        sb.AppendLine("    public void Dispose()");
        sb.AppendLine("    {");
        sb.AppendLine("        var d = global::System.Threading.Interlocked.Exchange(ref _detach, null);");
        sb.AppendLine("        d?.Invoke();");
        sb.AppendLine("    }");
        sb.AppendLine("}");
        sb.AppendLine();
    }

    /// <summary>
    /// The client method of a hub method: its name with the suffix <c>Async</c>, once (#228),
    /// as for a REST operation. The hub is invoked under the method's own name.
    /// </summary>
    private static string MethodName(HubContract hub, HubMethod method) => MemberNames(hub)[method].Name;

    /// <summary>The subscription of a receiver event: <c>On</c> and its name, kept free of the client's own members (#287).</summary>
    private static string EventName(HubContract hub, HubMethod method) => MemberNames(hub)[method].Name;

    /// <summary>The name a hub method or an event would have without a clash: <c>Async</c> behind a method's name once (#228), <c>On</c> before an event's.</summary>
    private static string PlainMethodName(HubMethod method)
        => method.Name.EndsWith("Async", StringComparison.Ordinal) ? method.Name : method.Name + "Async";

    /// <summary>
    /// The client's names of a hub's methods and events (#287), with the name each would have had
    /// where it differs. The client's own members keep their names. Then every method and event
    /// keeps its plain name where it is free, the first one in the order of the hub where several
    /// want it. Each other one gets a trailing underscore, and more until the name is free, as a
    /// parameter that hides a name of the method's own gets one. SignalR invokes and sends under
    /// the hub's names all the same.
    /// </summary>
    private static Dictionary<HubMethod, (string Name, string Wanted)> MemberNames(HubContract hub)
    {
        var wanted = hub.ServerMethods.Select(m => (Member: m, Name: PlainMethodName(m)))
            .Concat(hub.ReceiverMethods.Select(e => (Member: e, Name: "On" + e.Name)))
            .ToList();
        var taken = new HashSet<string>(OwnMembers, StringComparer.Ordinal);
        var names = new Dictionary<HubMethod, (string, string)>(ReferenceEqualityComparer.Instance);
        foreach (var (member, name) in wanted)
        {
            if (taken.Add(name))
                names[member] = (name, name);
        }
        foreach (var (member, name) in wanted)
        {
            if (names.ContainsKey(member))
                continue;
            var free = name + "_";
            while (!taken.Add(free))
                free += "_";
            names[member] = (free, name);
        }
        return names;
    }

    /// <summary>
    /// The doc of a hub method or an event with the note that says why it has another name (#287),
    /// so that a search for the plain name finds it.
    /// </summary>
    private static string? WithRenameNote(HubContract hub, HubMethod member, string? doc, bool isEvent)
    {
        var (name, wanted) = MemberNames(hub)[member];
        if (name == wanted)
            return doc;
        var note = $"{(isEvent ? "Event" : "Hub method")} {member.InvocationName ?? member.Name} of the backend. Named {name} here because "
            + $"{(OwnMembers.Contains(wanted) ? $"the client has a member {wanted} of its own" : $"another member of this client is called {wanted}")}.";
        return string.IsNullOrWhiteSpace(doc) ? note : doc.TrimEnd() + " " + note;
    }

    /// <summary>
    /// What the generated hub client has itself: its lifecycle, its connection's state, the
    /// method that starts it, and the members of <c>object</c>. They keep their names.
    /// </summary>
    private static readonly HashSet<string> OwnMembers = new(StringComparer.Ordinal)
    {
        "StartAsync", "StopAsync", "RestartAsync", "DisposeAsync", "EnsureStartedAsync", "State", "ConnectionId",
        "OnReconnecting", "OnReconnected", "OnClosed",
        "Equals", "GetHashCode", "GetType", "ToString", "MemberwiseClone", "Finalize",
    };

    private static string BuildServerMethodReturnType(HubMethod method, TypeNameResolver typeNames)
    {
        if (method.ReturnType is null)
            return "global::System.Threading.Tasks.Task";
        return $"global::System.Threading.Tasks.Task<{ResultType(method, method.ReturnType, typeNames)}>";
    }

    /// <summary>The result of a server method, nullable where the server's can be null (#474).</summary>
    private static string ResultType(HubMethod method, TypeRef type, TypeNameResolver typeNames)
        => CSharpTypeRenderer.Render(type, typeNames) + (method.IsReturnNullable ? "?" : "");

    private static string BuildHubParameterList(HubMethod method, TypeNameResolver typeNames, bool includeCancellationToken)
    {
        var parts = method.Parameters.Select(p => BuildParameterDecl(p, typeNames)).ToList();
        if (includeCancellationToken)
            parts.Add($"global::System.Threading.CancellationToken {new HubMethodNames(method).CancellationToken} = default");
        return string.Join(", ", parts);
    }

    /// <summary>
    /// The names a generated hub method uses next to the hub method's parameters (#173), each of
    /// which steps aside for a parameter of its name: the cancellation token (<c>ct</c>, else
    /// <c>__ct</c>), and the field and the method it calls, which <c>this.</c> reaches past such a
    /// parameter. A method without one is generated as before.
    /// </summary>
    private sealed class HubMethodNames
    {
        public HubMethodNames(HubMethod method)
        {
            var taken = method.Parameters.Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
            CancellationToken = "ct";
            while (!taken.Add(CancellationToken))
                CancellationToken = "_" + (CancellationToken.StartsWith('_') ? "" : "_") + CancellationToken;
            Connection = taken.Contains("_connection") ? "this._connection" : "_connection";
            EnsureStarted = taken.Contains("EnsureStartedAsync") ? "this.EnsureStartedAsync" : "EnsureStartedAsync";
        }

        public string CancellationToken { get; }

        public string Connection { get; }

        public string EnsureStarted { get; }
    }

    private static string BuildParameterDecl(HubParameter p, TypeNameResolver typeNames)
    {
        var typeExpr = CSharpTypeRenderer.Render(p.Type, typeNames);
        if (p.IsNullable)
            typeExpr += "?";
        return $"{typeExpr} {CSharpIdentifier.Escape(p.Name)}";
    }

    private static string BuildParameterTypeWithNullability(HubParameter p, TypeNameResolver typeNames)
    {
        var typeExpr = CSharpTypeRenderer.Render(p.Type, typeNames);
        return p.IsNullable ? typeExpr + "?" : typeExpr;
    }

    private static string BuildReceiverHandlerType(HubMethod method, TypeNameResolver typeNames)
    {
        if (method.Parameters.Count == 0)
            return "global::System.Action";
        var typeArgs = string.Join(", ", method.Parameters.Select(p => BuildParameterTypeWithNullability(p, typeNames)));
        return $"global::System.Action<{typeArgs}>";
    }
}
