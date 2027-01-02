using SignWeave.Templating;
using System.Text;
using Scriban.Runtime;
using SignWeave.Core.IR;

namespace SignWeave.Generators.TypeScript.Emitters;

internal static class HubClientEmitter
{
    public static EmittedFile Emit(Model model, GeneratorOptions options)
    {
        // The schema's types under an alias where they are named like a global the file uses (#243).
        var typeNames = TypeNameResolver.For(model).ImportingInto();
        var body = BuildBody(model, typeNames);
        var template = TemplateLoader.Load("hub_client");

        var ctx = TemplateContexts.Create();
        var so = new ScriptObject();
        so["banner"] = options.EmitBanner;
        so["generator_version"] = options.GeneratorVersion;
        so["body"] = body;
        so["schema_import"] = BuildSchemaImport(model, typeNames);
        ctx.PushGlobal(so);

        return new EmittedFile("hub-client.ts", template.Render(ctx));
    }

    private static string BuildSchemaImport(Model model, TypeNameResolver typeNames)
    {
        var names = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var hub in model.Hubs)
        {
            foreach (var method in hub.ServerMethods)
            {
                foreach (var p in method.Parameters)
                    CollectNamedTypes(p.Type, typeNames, names, TypeDirections.Sent);
                if (method.ReturnType is not null)
                    CollectNamedTypes(method.ReturnType, typeNames, names, TypeDirections.Received);
            }
            foreach (var method in hub.ReceiverMethods)
            {
                foreach (var p in method.Parameters)
                    CollectNamedTypes(p.Type, typeNames, names, TypeDirections.Received);
            }
        }
        return names.Count > 0
            ? "import type { " + string.Join(", ", names.Select(TypeNameResolver.ImportOf)) + " } from \"./schema\";"
            : "";
    }

    private static void CollectNamedTypes(TypeRef typeRef, TypeNameResolver typeNames, SortedSet<string> names, TypeDirections direction)
    {
        switch (typeRef)
        {
            case NamedTypeRef named:
                names.Add(typeNames.Resolve(named.Target, direction));
                foreach (var arg in named.TypeArguments)
                    CollectNamedTypes(arg, typeNames, names, direction);
                break;
            case ArrayTypeRef arr:
                CollectNamedTypes(arr.Element, typeNames, names, direction);
                break;
            case ListTypeRef list:
                CollectNamedTypes(list.Element, typeNames, names, direction);
                break;
            case MapTypeRef map:
                CollectNamedTypes(map.Key, typeNames, names, direction);
                CollectNamedTypes(map.Value, typeNames, names, direction);
                break;
        }
    }

    private static string BuildBody(Model model, TypeNameResolver typeNames)
    {
        var sb = new StringBuilder();
        // What the client receives has its numbers as the hubs' options write them (ADR 0042).
        var numbers = model.Serialization.SignalR.NumberFormat;
        foreach (var hub in model.Hubs)
        {
            AppendInterface(sb, hub, typeNames, numbers);
            AppendFactory(sb, hub, typeNames, numbers);
        }
        return sb.ToString();
    }

    private static void AppendInterface(StringBuilder sb, HubContract hub, TypeNameResolver typeNames, NumberWireFormat numbers)
    {
        DocComments.Append(sb, HubAuthorizationDocs.Connect(hub,
            "Without a valid token (accessTokenFactory) the server refuses the connection: start() fails, and refusedStatus(error) is 401, or 403 for a user that fails a requirement."),
            obsolete: null);
        sb.Append("export interface ").Append(hub.Name).AppendLine("HubClient {");

        // Server-invokable methods (client → server).
        var methodNames = MethodNames(hub);
        foreach (var method in hub.ServerMethods)
        {
            DocComments.Append(sb, HubAuthorizationDocs.Join(WithRenameNote(method, methodNames[method]), HubAuthorizationDocs.Invoke(hub, method,
                "the server refuses a call of a user that fails it, and the promise rejects; the connection stays open.")), method.Obsolete, indent: "    ");
            sb.Append("    ").Append(TsSyntax.MethodSignatureName(methodNames[method])).Append('(');
            sb.Append(BuildParameterList(method, typeNames, TypeDirections.Sent, ParameterNames(method, ServerMethodNames), NumberWireFormat.Number));
            sb.Append("): Promise<").Append(method.ReturnType is null ? "void" : Result(method, method.ReturnType, typeNames, numbers)).AppendLine(">;");
        }

        if (hub.ServerMethods.Count > 0 && hub.ReceiverMethods.Count > 0)
            sb.AppendLine();

        // Receiver subscriptions (server → client).
        foreach (var method in hub.ReceiverMethods)
        {
            DocComments.Append(sb, method.XmlDoc, method.Obsolete, indent: "    ");
            sb.Append("    on").Append(method.Name).Append("(handler: (");
            sb.Append(BuildParameterList(method, typeNames, TypeDirections.Received, ParameterNames(method, ReceiverMethodNames), numbers));
            sb.Append(") => void): Unsubscribe;");
            sb.AppendLine();
        }

        sb.AppendLine("}").AppendLine();
    }

    /// <summary>A type the client receives, with its numbers as the hubs' options write them (ADR 0042).</summary>
    private static string Received(TypeRef type, TypeNameResolver typeNames, NumberWireFormat numbers)
        => TypeRenderer.Render(type, typeNames, numbers: NumberKinds.For(type, numbers));

    /// <summary>The result of a server method, with <c>null</c> where the server's can be null (#474).</summary>
    private static string Result(HubMethod method, TypeRef type, TypeNameResolver typeNames, NumberWireFormat numbers)
        => Received(type, typeNames, numbers) + (method.IsReturnNullable ? " | null" : "");

    private static void AppendFactory(StringBuilder sb, HubContract hub, TypeNameResolver typeNames, NumberWireFormat numbers)
    {
        sb.Append("export function create").Append(hub.Name).AppendLine("HubClient(connection: HubConnection): " + hub.Name + "HubClient {")
          .AppendLine("    return {");

        // Server methods.
        var methodNames = MethodNames(hub);
        foreach (var method in hub.ServerMethods)
        {
            var names = ParameterNames(method, ServerMethodNames);
            sb.Append("        ").Append(methodNames[method]).Append('(');
            sb.Append(BuildParameterList(method, typeNames, TypeDirections.Sent, names, NumberWireFormat.Number));
            sb.Append("): Promise<").Append(method.ReturnType is null ? "void" : Result(method, method.ReturnType, typeNames, numbers)).Append("> {");
            sb.AppendLine();
            var args = names.Count == 0 ? "" : ", " + string.Join(", ", names);
            // SignalR calls the method by its own name, whatever the client calls it (#56).
            var target = TsSyntax.Quoted(method.InvocationName ?? method.Name);
            if (method.ReturnType is null)
                sb.Append("            return connection.invoke(").Append(target).Append(args).AppendLine(");");
            else
                sb.Append("            return connection.invoke<").Append(Result(method, method.ReturnType, typeNames, numbers)).Append(">(").Append(target).Append(args).AppendLine(");");
            sb.AppendLine("        },");
        }

        // Receiver methods.
        foreach (var method in hub.ReceiverMethods)
        {
            var names = ParameterNames(method, ReceiverMethodNames);
            sb.Append("        on").Append(method.Name).Append("(handler: (");
            sb.Append(BuildParameterList(method, typeNames, TypeDirections.Received, names, numbers));
            sb.AppendLine(") => void): Unsubscribe {");

            // Build a wrapper that forwards positional args to the typed handler.
            var handlerArgs = string.Join(", ", names);
            sb.Append("            const wrapped = (");
            sb.Append(string.Join(", ", method.Parameters.Select((p, i) =>
            {
                var typeExpr = Received(p.Type, typeNames, numbers);
                var nullSuffix = p.IsNullable ? " | null" : "";
                return $"{names[i]}: {typeExpr}{nullSuffix}";
            })));
            sb.Append(") => handler(").Append(handlerArgs).AppendLine(");");
            var target = TsSyntax.Quoted(method.InvocationName ?? method.Name);
            sb.Append("            connection.on(").Append(target).AppendLine(", wrapped);");
            sb.Append("            return () => connection.off(").Append(target).AppendLine(", wrapped);");
            sb.AppendLine("        },");
        }

        sb.AppendLine("    };").AppendLine("}").AppendLine();
    }

    /// <param name="method">The hub method or the receiver event.</param>
    /// <param name="typeNames">The names of the model's types.</param>
    /// <param name="direction">Sent for a method the client invokes, received for a receiver event (ADR 0033).</param>
    /// <param name="names">The parameters' identifiers, from <see cref="ParameterNames"/>.</param>
    /// <param name="numbers">How the server writes the numbers of a parameter the client receives (ADR 0042); for one it sends, plain numbers.</param>
    private static string BuildParameterList(HubMethod method, TypeNameResolver typeNames, TypeDirections direction, IReadOnlyList<string> names, NumberWireFormat numbers)
    {
        return string.Join(", ", method.Parameters.Select((p, i) =>
        {
            var typeExpr = TypeRenderer.Render(p.Type, typeNames, direction: direction, numbers: NumberKinds.For(p.Type, numbers));
            var nullSuffix = p.IsNullable ? " | null" : "";
            var optional = p.IsRequired ? "" : "?";
            return $"{names[i]}{optional}: {typeExpr}{nullSuffix}";
        }));
    }

    /// <summary>
    /// Words a parameter cannot be called: the reserved words, also those of strict mode, which
    /// a module is in, and those a parameter of a strict function cannot have (#173).
    /// </summary>
    private static readonly HashSet<string> Reserved = new(TsSyntax.ReservedWords, StringComparer.Ordinal) { "arguments", "eval" };

    /// <summary>What the factory's method of a hub method uses besides its parameters.</summary>
    private static readonly HashSet<string> ServerMethodNames = new(StringComparer.Ordinal) { "connection" };

    /// <summary>What the factory's subscription of an event uses besides its parameters.</summary>
    private static readonly HashSet<string> ReceiverMethodNames = new(StringComparer.Ordinal) { "connection", "handler" };

    /// <summary>
    /// The identifiers of a hub method's or an event's parameters (#173): the parameter's name,
    /// with a trailing underscore where TypeScript reserves the word or where the generated
    /// method uses the name itself (<c>connection</c>, <c>handler</c>), and more of them until no
    /// other parameter has it. SignalR passes arguments by position, so callers are unaffected.
    /// </summary>
    private static IReadOnlyList<string> ParameterNames(HubMethod method, HashSet<string> used)
    {
        var taken = new HashSet<string>(method.Parameters.Select(p => p.Name), StringComparer.Ordinal);
        var names = new List<string>();
        foreach (var p in method.Parameters)
        {
            if (!Reserved.Contains(p.Name) && !used.Contains(p.Name))
            {
                names.Add(p.Name);
                continue;
            }
            var name = p.Name + "_";
            while (!taken.Add(name))
                name += "_";
            names.Add(name);
        }
        return names;
    }

    /// <summary>
    /// The client's names of a hub's methods (#270): the method's name with its first letter in
    /// lower case, with a trailing underscore where that is the subscription of an event
    /// (<c>on</c> and the event's name), and more of them until no other member has it, as a
    /// parameter that hides a name the method uses gets one. <c>then</c> is taken as well (#287):
    /// it would make the client object a thenable that <c>await</c> calls. The subscriptions keep
    /// their names; SignalR calls the method by its own name, whatever the client calls it.
    /// </summary>
    private static Dictionary<HubMethod, string> MethodNames(HubContract hub)
    {
        var taken = new HashSet<string>(hub.ReceiverMethods.Select(e => "on" + e.Name), StringComparer.Ordinal) { "then" };
        var methods = hub.ServerMethods.Select(m => LowerFirst(m.Name)).ToList();
        var names = new Dictionary<HubMethod, string>(ReferenceEqualityComparer.Instance);
        for (var i = 0; i < hub.ServerMethods.Count; i++)
        {
            var name = methods[i];
            if (taken.Contains(name))
            {
                name += "_";
                while (taken.Contains(name) || methods.Contains(name))
                    name += "_";
            }
            taken.Add(name);
            names[hub.ServerMethods[i]] = name;
        }
        return names;
    }

    /// <summary>
    /// The doc of a hub method, with a note where the client calls it otherwise (#270, #287),
    /// so that a search for the plain name finds it.
    /// </summary>
    private static string? WithRenameNote(HubMethod method, string name)
    {
        var plain = LowerFirst(method.Name);
        if (name == plain)
            return method.XmlDoc;
        var why = plain == "then"
            ? "a method then would make the client a thenable, which await calls"
            : $"the client has a member {plain} of its own";
        var note = $"Hub method {method.InvocationName ?? method.Name} of the backend. Named {name} here because {why}.";
        return string.IsNullOrWhiteSpace(method.XmlDoc) ? note : method.XmlDoc.TrimEnd() + " " + note;
    }

    private static string LowerFirst(string s)
        => string.IsNullOrEmpty(s) ? s : char.ToLowerInvariant(s[0]) + s[1..];
}
