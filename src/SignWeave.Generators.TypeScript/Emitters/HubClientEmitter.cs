using System.Text;
using Scriban;
using Scriban.Runtime;
using SignWeave.Core.IR;

namespace SignWeave.Generators.TypeScript.Emitters;

internal static class HubClientEmitter
{
    public static EmittedFile Emit(Model model, GeneratorOptions options)
    {
        var typeNames = TypeNameResolver.For(model);
        var body = BuildBody(model, typeNames);
        var template = TemplateLoader.Load("hub_client");

        var ctx = new TemplateContext();
        var so = new ScriptObject();
        so["banner"] = options.EmitBanner;
        so["generator_version"] = options.GeneratorVersion;
        so["ir_version"] = options.IrVersion;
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
            ? "import type { " + string.Join(", ", names) + " } from \"./schema\";"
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
        foreach (var hub in model.Hubs)
        {
            AppendInterface(sb, hub, typeNames);
            AppendFactory(sb, hub, typeNames);
        }
        return sb.ToString();
    }

    private static void AppendInterface(StringBuilder sb, HubContract hub, TypeNameResolver typeNames)
    {
        sb.Append("export interface ").Append(hub.Name).AppendLine("HubClient {");

        // Server-invokable methods (client → server).
        foreach (var method in hub.ServerMethods)
        {
            DocComments.Append(sb, method.XmlDoc, method.Obsolete, indent: "    ");
            sb.Append("    ").Append(LowerFirst(method.Name)).Append('(');
            sb.Append(BuildParameterList(method, typeNames, TypeDirections.Sent));
            sb.Append("): Promise<").Append(method.ReturnType is null ? "void" : TypeRenderer.Render(method.ReturnType, typeNames)).AppendLine(">;");
        }

        if (hub.ServerMethods.Count > 0 && hub.ReceiverMethods.Count > 0)
            sb.AppendLine();

        // Receiver subscriptions (server → client).
        foreach (var method in hub.ReceiverMethods)
        {
            DocComments.Append(sb, method.XmlDoc, method.Obsolete, indent: "    ");
            sb.Append("    on").Append(method.Name).Append("(handler: (");
            sb.Append(BuildParameterList(method, typeNames, TypeDirections.Received));
            sb.Append(") => void): Unsubscribe;");
            sb.AppendLine();
        }

        sb.AppendLine("}").AppendLine();
    }

    private static void AppendFactory(StringBuilder sb, HubContract hub, TypeNameResolver typeNames)
    {
        sb.Append("export function create").Append(hub.Name).AppendLine("HubClient(connection: HubConnection): " + hub.Name + "HubClient {")
          .AppendLine("    return {");

        // Server methods.
        foreach (var method in hub.ServerMethods)
        {
            sb.Append("        ").Append(LowerFirst(method.Name)).Append('(');
            sb.Append(BuildParameterList(method, typeNames, TypeDirections.Sent));
            sb.Append("): Promise<").Append(method.ReturnType is null ? "void" : TypeRenderer.Render(method.ReturnType, typeNames)).Append("> {");
            sb.AppendLine();
            var args = method.Parameters.Count == 0 ? "" : ", " + string.Join(", ", method.Parameters.Select(p => p.Name));
            // SignalR calls the method by its own name, whatever the client calls it (#56).
            var target = TsSyntax.Quoted(method.InvocationName ?? method.Name);
            if (method.ReturnType is null)
                sb.Append("            return connection.invoke(").Append(target).Append(args).AppendLine(");");
            else
                sb.Append("            return connection.invoke<").Append(TypeRenderer.Render(method.ReturnType, typeNames)).Append(">(").Append(target).Append(args).AppendLine(");");
            sb.AppendLine("        },");
        }

        // Receiver methods.
        foreach (var method in hub.ReceiverMethods)
        {
            sb.Append("        on").Append(method.Name).Append("(handler: (");
            sb.Append(BuildParameterList(method, typeNames, TypeDirections.Received));
            sb.AppendLine(") => void): Unsubscribe {");

            // Build a wrapper that forwards positional args to the typed handler.
            var handlerArgs = string.Join(", ", method.Parameters.Select(p => p.Name));
            sb.Append("            const wrapped = (");
            sb.Append(string.Join(", ", method.Parameters.Select(p =>
            {
                var typeExpr = TypeRenderer.Render(p.Type, typeNames);
                var nullSuffix = p.IsNullable ? " | null" : "";
                return $"{p.Name}: {typeExpr}{nullSuffix}";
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
    private static string BuildParameterList(HubMethod method, TypeNameResolver typeNames, TypeDirections direction)
    {
        return string.Join(", ", method.Parameters.Select(p =>
        {
            var typeExpr = TypeRenderer.Render(p.Type, typeNames, direction: direction);
            var nullSuffix = p.IsNullable ? " | null" : "";
            var optional = p.IsRequired ? "" : "?";
            return $"{p.Name}{optional}: {typeExpr}{nullSuffix}";
        }));
    }

    private static string LowerFirst(string s)
        => string.IsNullOrEmpty(s) ? s : char.ToLowerInvariant(s[0]) + s[1..];
}
