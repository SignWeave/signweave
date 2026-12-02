using Scriban;
using Scriban.Runtime;
using SignWeave.Core.IR;
using SignWeave.Generators.TypeScript;
using SignWeave.Templating;
using TsFile = SignWeave.Generators.TypeScript.EmittedFile;

namespace SignWeave.Generators.Vue.Emitters;

internal static class ComposablesEmitter
{
    public static IReadOnlyList<TsFile> EmitAll(Model model, GeneratorOptions options)
    {
        var files = new List<TsFile>();
        if (!ClientEntry.Has(model))
            return files;

        // The provide/inject of the entry point (#88, ADR 0037), which the other composables take
        // their client from when they are called without an adapter or a URL.
        var root = ClientEntry.RootName(model);
        files.Add(EmitEntryComposable(root, model.Hubs.Count > 0, model.Rest.Count > 0, options));

        if (options.RestWrappers)
        {
            foreach (var resource in model.Rest)
                files.Add(EmitRestComposable(resource, root, options));
        }

        foreach (var hub in model.Hubs)
            files.Add(EmitHubComposable(hub, root, options));

        return files;
    }

    /// <summary>What a composable that needs the provided client says where none is provided; <paramref name="caller"/> is that composable.</summary>
    private static string NoClient(string root, string caller)
        => $"{caller}() found no {root}Client: install one with app.use({root}ClientPlugin, create{root}Client({{ baseUrl }})), "
           + $"or call provide{root}Client(client) in the setup() of a parent component.";

    private static TsFile EmitEntryComposable(string root, bool hasHubs, bool hasRest, GeneratorOptions options)
    {
        var template = TemplateLoader.Load("composable_entry");
        var (ctx, so) = BuildContext(options, root);
        so["no_client"] = NoClient(root, $"use{root}Client");
        so["has_hubs"] = hasHubs;
        // The helpers and types of a result (#292), as client.ts exports them.
        so["runtime_exports"] = hasRest ? RuntimeNames.Exports("../runtime/http-adapter") : "";
        return new TsFile($"composables/use{root}Client.ts", template.Render(ctx));
    }

    private static TsFile EmitRestComposable(RestResource resource, string root, GeneratorOptions options)
    {
        var template = TemplateLoader.Load("composable_rest");
        var (ctx, so) = BuildContext(options, root);
        so["resource_name"] = resource.Name;
        so["no_client_rest"] = NoClient(root, $"use{resource.Name}Client");
        so["member"] = ClientEntry.MemberName(resource.Name);
        var rendered = template.Render(ctx);
        return new TsFile($"composables/use{resource.Name}Client.ts", rendered);
    }

    private static TsFile EmitHubComposable(HubContract hub, string root, GeneratorOptions options)
    {
        var template = TemplateLoader.Load("composable_hub");
        var (ctx, so) = BuildContext(options, root);
        so["hub_name"] = hub.Name;
        so["no_client_hub"] = NoClient(root, $"use{hub.Name}Hub");
        so["member"] = ClientEntry.MemberName(hub.Name);
        so["connect_doc"] = HubAuthorizationDocs.Connect(hub,
            "Pass accessTokenFactory, or give the provided client one for the shared connection. Without a valid token the server refuses the connection: error then holds the error, and refusedStatus(error) from hub-client is 401, or 403 for a user that fails a requirement.") ?? "";
        var rendered = template.Render(ctx);
        return new TsFile($"composables/use{hub.Name}Hub.ts", rendered);
    }

    private static (TemplateContext Ctx, ScriptObject So) BuildContext(GeneratorOptions options, string root)
    {
        var ctx = TemplateContexts.Create();
        var so = new ScriptObject();
        so["banner"] = options.EmitBanner;
        so["generator_version"] = options.GeneratorVersion;
        so["ir_version"] = options.IrVersion;
        so["root"] = root;
        ctx.PushGlobal(so);
        return (ctx, so);
    }
}
