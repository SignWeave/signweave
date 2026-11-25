using System.Text;
using Scriban;
using Scriban.Runtime;
using SignWeave.Core.IR;

namespace SignWeave.Generators.DotNet.Emitters;

internal static class HubClientEmitter
{
    public static EmittedFile Emit(Model model, GeneratorOptions options)
    {
        var body = BuildBody(model);
        var template = TemplateLoader.Load("hub_clients");

        var ctx = new TemplateContext();
        var so = new ScriptObject();
        so["banner"] = options.EmitBanner;
        so["generator_version"] = options.GeneratorVersion;
        so["ir_version"] = options.IrVersion;
        so["root_namespace"] = options.RootNamespace;
        so["body"] = body;
        ctx.PushGlobal(so);

        return new EmittedFile("Hubs/HubClients.cs", template.Render(ctx));
    }

    private static string BuildBody(Model model)
    {
        var sb = new StringBuilder();
        var typeNames = TypeNameResolver.For(model);
        ObsoleteRendering.AppendPragmaSuppression(sb, model);
        foreach (var hub in model.Hubs)
        {
            AppendInterface(sb, hub, typeNames);
            AppendClass(sb, hub, typeNames);
        }
        AppendHandlerSubscription(sb);
        return sb.ToString();
    }

    private static void AppendInterface(StringBuilder sb, HubContract hub, TypeNameResolver typeNames)
    {
        sb.Append("public interface I").Append(hub.Name).AppendLine("HubClient : global::System.IAsyncDisposable");
        sb.AppendLine("{");

        foreach (var method in hub.ServerMethods)
        {
            DocComment.Append(sb, method.XmlDoc, indent: "    ");
            ObsoleteRendering.AppendAttribute(sb, method.Obsolete, indent: "    ");
            sb.Append("    ").Append(BuildServerMethodReturnType(method, typeNames)).Append(' ').Append(MethodName(method)).Append('(');
            sb.Append(BuildHubParameterList(method, typeNames, includeCancellationToken: true));
            sb.AppendLine(");");
        }

        if (hub.ServerMethods.Count > 0 && hub.ReceiverMethods.Count > 0)
            sb.AppendLine();

        foreach (var method in hub.ReceiverMethods)
        {
            DocComment.Append(sb, method.XmlDoc, indent: "    ");
            ObsoleteRendering.AppendAttribute(sb, method.Obsolete, indent: "    ");
            sb.Append("    global::System.IDisposable On").Append(method.Name).Append('(').Append(BuildReceiverHandlerType(method, typeNames)).AppendLine(" handler);");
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

    private static void AppendClass(StringBuilder sb, HubContract hub, TypeNameResolver typeNames)
    {
        sb.Append("public sealed class ").Append(hub.Name).Append("HubClient : I").Append(hub.Name).Append("HubClient, global::System.IAsyncDisposable").AppendLine();
        sb.AppendLine("{");
        sb.AppendLine("    private readonly global::Microsoft.AspNetCore.SignalR.Client.HubConnection _connection;");
        sb.AppendLine("    private readonly global::System.Threading.SemaphoreSlim _connectGate = new global::System.Threading.SemaphoreSlim(1, 1);");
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
        sb.AppendLine("            await _connection.StartAsync(ct).ConfigureAwait(false);");
        sb.AppendLine("        }");
        sb.AppendLine("        finally { try { _connectGate.Release(); } catch (global::System.ObjectDisposedException) { } }");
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
        sb.AppendLine("        await _connectGate.WaitAsync().ConfigureAwait(false);");
        sb.AppendLine("        try");
        sb.AppendLine("        {");
        sb.AppendLine("            if (_connection.State != global::Microsoft.AspNetCore.SignalR.Client.HubConnectionState.Disconnected)");
        sb.AppendLine("                await _connection.StopAsync().ConfigureAwait(false);");
        sb.AppendLine("            await _connection.DisposeAsync().ConfigureAwait(false);");
        sb.AppendLine("        }");
        sb.AppendLine("        finally { _connectGate.Release(); }");
        sb.AppendLine("        _connectGate.Dispose();");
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
        sb.AppendLine("                await _connection.StartAsync(ct).ConfigureAwait(false);");
        sb.AppendLine("        }");
        sb.AppendLine("        finally { try { _connectGate.Release(); } catch (global::System.ObjectDisposedException) { } }");
        sb.AppendLine("    }");
        sb.AppendLine();

        foreach (var method in hub.ServerMethods)
        {
            // The implementation carries [Obsolete] too, so call sites typed as the
            // concrete client class (not just the interface) also get CS0618/CS0619.
            ObsoleteRendering.AppendAttribute(sb, method.Obsolete, indent: "    ");
            var names = new HubMethodNames(method);
            sb.Append("    public async ").Append(BuildServerMethodReturnType(method, typeNames)).Append(' ').Append(MethodName(method)).Append('(');
            sb.Append(BuildHubParameterList(method, typeNames, includeCancellationToken: true));
            sb.AppendLine(")");
            sb.AppendLine("    {");
            sb.Append("        await ").Append(names.EnsureStarted).Append('(').Append(names.CancellationToken).AppendLine(").ConfigureAwait(false);");

            var argList = method.Parameters.Count == 0 ? "" : ", " + string.Join(", ", method.Parameters.Select(p => CSharpIdentifier.Escape(p.Name)));
            if (method.ReturnType is null)
                sb.Append("        await ").Append(names.Connection).Append(".InvokeAsync(\"").Append(method.InvocationName ?? method.Name).Append("\"").Append(argList)
                  .Append(", ").Append(names.CancellationToken).AppendLine(").ConfigureAwait(false);");
            else
                sb.Append("        return await ").Append(names.Connection).Append(".InvokeAsync<").Append(CSharpTypeRenderer.Render(method.ReturnType, typeNames)).Append(">(\"")
                  .Append(method.InvocationName ?? method.Name).Append("\"").Append(argList).Append(", ").Append(names.CancellationToken).AppendLine(").ConfigureAwait(false);");

            sb.AppendLine("    }");
            sb.AppendLine();
        }

        foreach (var method in hub.ReceiverMethods)
        {
            ObsoleteRendering.AppendAttribute(sb, method.Obsolete, indent: "    ");
            sb.Append("    public global::System.IDisposable On").Append(method.Name).Append('(').Append(BuildReceiverHandlerType(method, typeNames)).AppendLine(" handler)");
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
    private static string MethodName(HubMethod method)
        => method.Name.EndsWith("Async", StringComparison.Ordinal) ? method.Name : method.Name + "Async";

    private static string BuildServerMethodReturnType(HubMethod method, TypeNameResolver typeNames)
    {
        if (method.ReturnType is null)
            return "global::System.Threading.Tasks.Task";
        return $"global::System.Threading.Tasks.Task<{CSharpTypeRenderer.Render(method.ReturnType, typeNames)}>";
    }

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
