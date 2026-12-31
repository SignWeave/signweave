using SignWeave.Templating;
using System.Text;
using Scriban.Runtime;
using SignWeave.Core.IR;

namespace SignWeave.Generators.TypeScript.Emitters;

/// <summary>
/// <c>client.ts</c>, the entry point of the TypeScript family (#88, ADR 0037):
/// <c>create&lt;Root&gt;Client(options)</c> with the REST clients by controller on one HTTP adapter
/// and the hubs by name, one shared connection each. It imports <c>@microsoft/signalr</c> only
/// where the backend has hubs.
/// </summary>
internal static class ClientEntryEmitter
{
    public static EmittedFile Emit(Model model, GeneratorOptions options)
    {
        var template = TemplateLoader.Load("client");
        var ctx = TemplateContexts.Create();
        var so = new ScriptObject();
        so["banner"] = options.EmitBanner;
        so["generator_version"] = options.GeneratorVersion;
        so["root"] = ClientEntry.RootName(model);
        so["has_rest"] = model.Rest.Count > 0;
        so["has_hubs"] = model.Hubs.Count > 0;
        so["runtime_exports"] = RuntimeNames.Exports("./runtime/http-adapter", "./runtime/http-client");
        so["params_exports"] = ParamsExports(model);
        so["exports_queries"] = options.ExportsQueries && model.Rest.Count > 0;

        var restMembers = new StringBuilder();
        var restValues = new StringBuilder();
        foreach (var resource in model.Rest)
        {
            var member = ClientEntry.MemberName(resource.Name);
            restMembers.Append("        readonly ").Append(member).Append(": restClients.").Append(resource.Name).AppendLine("ClientWithUrls;");
            restValues.Append("            ").Append(TsSyntax.LiteralPropertyKey(member)).Append(": restClients.create").Append(resource.Name).AppendLine("Client(adapter),");
        }

        var hubOptions = new StringBuilder();
        var hubMembers = new StringBuilder();
        var hubValues = new StringBuilder();
        foreach (var hub in model.Hubs)
        {
            var member = ClientEntry.MemberName(hub.Name);
            hubOptions.Append("        ").Append(member).AppendLine("?: HubOptions;");
            hubMembers.Append("        readonly ").Append(member).Append(": SharedHub<hubClients.").Append(hub.Name).AppendLine("HubClient>;");
            // The path read from MapHub; none where it could not be read (#64). SW3007 says so for
            // .NET targets only, so the entry point says it when the hub is first used.
            var detected = hub.RoutePath is null ? "undefined" : TsSyntax.Quoted(hub.RoutePath);
            hubValues.Append("            get ").Append(member).Append("() {").AppendLine()
                .Append("                return hub(").Append(TsSyntax.Quoted(member)).Append(", ").Append(detected)
                .Append(", hubClients.create").Append(hub.Name).AppendLine("HubClient);")
                .AppendLine("            },");
        }

        so["rest_members"] = restMembers.ToString();
        so["rest_values"] = restValues.ToString();
        so["hub_options"] = hubOptions.ToString();
        so["hub_members"] = hubMembers.ToString();
        so["hub_values"] = hubValues.ToString();
        ctx.PushGlobal(so);

        return new EmittedFile(ClientEntry.File, template.Render(ctx));
    }

    /// <summary>
    /// The export of the types of the params objects (ADR 0044), one per line in the model's order,
    /// so that a caller names them from the entry point, as the Variables types of <c>queries.ts</c>.
    /// Empty where no operation has a plain query or header value.
    /// </summary>
    private static string ParamsExports(Model model)
    {
        var names = new ParamsObjects(model).Names;
        if (names.Count == 0)
            return "";
        var sb = new StringBuilder();
        sb.AppendLine("export type {");
        foreach (var name in names)
            sb.Append("    ").Append(name).AppendLine(",");
        sb.AppendLine("} from \"./rest-client\";");
        return sb.ToString();
    }
}
