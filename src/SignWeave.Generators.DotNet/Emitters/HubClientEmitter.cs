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
        foreach (var hub in model.Hubs)
        {
            AppendInterface(sb, hub);
            AppendClass(sb, hub);
        }
        return sb.ToString();
    }

    private static void AppendInterface(StringBuilder sb, HubContract hub)
    {
        sb.Append("public interface I").Append(hub.Name).AppendLine("HubClient");
        sb.AppendLine("{");

        foreach (var method in hub.ServerMethods)
        {
            AppendDocComment(sb, method.XmlDoc, indent: "    ");
            sb.Append("    ").Append(BuildServerMethodReturnType(method)).Append(' ').Append(method.Name).Append("Async(");
            sb.Append(BuildHubParameterList(method, includeCancellationToken: true));
            sb.AppendLine(");");
        }

        if (hub.ServerMethods.Count > 0 && hub.ReceiverMethods.Count > 0)
            sb.AppendLine();

        foreach (var method in hub.ReceiverMethods)
        {
            AppendDocComment(sb, method.XmlDoc, indent: "    ");
            sb.Append("    global::System.IDisposable On").Append(method.Name).Append('(').Append(BuildReceiverHandlerType(method)).AppendLine(" handler);");
        }

        sb.AppendLine("}").AppendLine();
    }

    private static void AppendClass(StringBuilder sb, HubContract hub)
    {
        sb.Append("public sealed class ").Append(hub.Name).Append("HubClient : I").Append(hub.Name).AppendLine("HubClient");
        sb.AppendLine("{");
        sb.AppendLine("    private readonly global::Microsoft.AspNetCore.SignalR.Client.HubConnection _connection;");
        sb.AppendLine();
        sb.Append("    public ").Append(hub.Name).AppendLine("HubClient(global::Microsoft.AspNetCore.SignalR.Client.HubConnection connection)");
        sb.AppendLine("    {");
        sb.AppendLine("        _connection = connection;");
        sb.AppendLine("    }");
        sb.AppendLine();
        sb.AppendLine("    /// <summary>");
        sb.AppendLine("    /// The underlying SignalR connection. Exposed so consumers can attach");
        sb.AppendLine("    /// lifecycle handlers (Reconnecting, Reconnected, Closed) and inspect");
        sb.AppendLine("    /// state without subclassing.");
        sb.AppendLine("    /// </summary>");
        sb.AppendLine("    public global::Microsoft.AspNetCore.SignalR.Client.HubConnection Connection => _connection;");
        sb.AppendLine();

        foreach (var method in hub.ServerMethods)
        {
            sb.Append("    public ").Append(BuildServerMethodReturnType(method)).Append(' ').Append(method.Name).Append("Async(");
            sb.Append(BuildHubParameterList(method, includeCancellationToken: true));
            sb.AppendLine(")");

            var argList = method.Parameters.Count == 0 ? "" : ", " + string.Join(", ", method.Parameters.Select(p => p.Name));
            if (method.ReturnType is null)
                sb.Append("        => _connection.InvokeAsync(\"").Append(method.Name).Append("\"").Append(argList).AppendLine(", ct);");
            else
                sb.Append("        => _connection.InvokeAsync<").Append(CSharpTypeRenderer.Render(method.ReturnType)).Append(">(\"")
                  .Append(method.Name).Append("\"").Append(argList).AppendLine(", ct);");
            sb.AppendLine();
        }

        foreach (var method in hub.ReceiverMethods)
        {
            sb.Append("    public global::System.IDisposable On").Append(method.Name).Append('(').Append(BuildReceiverHandlerType(method)).AppendLine(" handler)");
            sb.Append("        => _connection.On");
            if (method.Parameters.Count > 0)
            {
                sb.Append('<');
                sb.Append(string.Join(", ", method.Parameters.Select(BuildParameterTypeWithNullability)));
                sb.Append('>');
            }
            sb.Append("(\"").Append(method.Name).AppendLine("\", handler);");
            sb.AppendLine();
        }

        sb.AppendLine("}").AppendLine();
    }

    private static string BuildServerMethodReturnType(HubMethod method)
    {
        if (method.ReturnType is null)
            return "global::System.Threading.Tasks.Task";
        return $"global::System.Threading.Tasks.Task<{CSharpTypeRenderer.Render(method.ReturnType)}>";
    }

    private static string BuildHubParameterList(HubMethod method, bool includeCancellationToken)
    {
        var parts = method.Parameters.Select(BuildParameterDecl).ToList();
        if (includeCancellationToken)
            parts.Add("global::System.Threading.CancellationToken ct = default");
        return string.Join(", ", parts);
    }

    private static string BuildParameterDecl(HubParameter p)
    {
        var typeExpr = CSharpTypeRenderer.Render(p.Type);
        if (p.IsNullable)
            typeExpr += "?";
        return $"{typeExpr} {p.Name}";
    }

    private static string BuildParameterTypeWithNullability(HubParameter p)
    {
        var typeExpr = CSharpTypeRenderer.Render(p.Type);
        return p.IsNullable ? typeExpr + "?" : typeExpr;
    }

    private static string BuildReceiverHandlerType(HubMethod method)
    {
        if (method.Parameters.Count == 0)
            return "global::System.Action";
        var typeArgs = string.Join(", ", method.Parameters.Select(BuildParameterTypeWithNullability));
        return $"global::System.Action<{typeArgs}>";
    }

    private static void AppendDocComment(StringBuilder sb, string? doc, string indent)
    {
        if (string.IsNullOrWhiteSpace(doc))
            return;
        sb.Append(indent).Append("/// <summary>").Append(doc.Replace("\n", " ")).AppendLine("</summary>");
    }
}
