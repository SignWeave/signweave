using Scriban;
using Scriban.Runtime;
using SignWeave.Core.IR;
using TsFile = SignWeave.Generators.TypeScript.EmittedFile;

namespace SignWeave.Generators.Vue.Emitters;

internal static class ComposablesEmitter
{
    public static IReadOnlyList<TsFile> EmitAll(Model model, GeneratorOptions options)
    {
        var files = new List<TsFile>();

        if (options.RestWrappers)
        {
            foreach (var resource in model.Rest)
                files.Add(EmitRestComposable(resource, options));
        }

        foreach (var hub in model.Hubs)
            files.Add(EmitHubComposable(hub, options));

        return files;
    }

    private static TsFile EmitRestComposable(RestResource resource, GeneratorOptions options)
    {
        var template = TemplateLoader.Load("composable_rest");
        var (ctx, so) = BuildContext(options);
        so["resource_name"] = resource.Name;
        var rendered = template.Render(ctx);
        return new TsFile($"composables/use{resource.Name}Client.ts", rendered);
    }

    private static TsFile EmitHubComposable(HubContract hub, GeneratorOptions options)
    {
        var template = TemplateLoader.Load("composable_hub");
        var (ctx, so) = BuildContext(options);
        so["hub_name"] = hub.Name;
        so["connect_doc"] = SignWeave.Generators.TypeScript.HubAuthorizationDocs.Connect(hub,
            "Pass accessTokenFactory. Without a valid token the server refuses the connection: error then holds the error, and refusedStatus(error) from hub-client is 401, or 403 for a user that fails a requirement.") ?? "";
        var rendered = template.Render(ctx);
        return new TsFile($"composables/use{hub.Name}Hub.ts", rendered);
    }

    private static (TemplateContext Ctx, ScriptObject So) BuildContext(GeneratorOptions options)
    {
        var ctx = new TemplateContext();
        var so = new ScriptObject();
        so["banner"] = options.EmitBanner;
        so["generator_version"] = options.GeneratorVersion;
        so["ir_version"] = options.IrVersion;
        ctx.PushGlobal(so);
        return (ctx, so);
    }
}
