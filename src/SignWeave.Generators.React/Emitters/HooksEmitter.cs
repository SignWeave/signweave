using Scriban;
using Scriban.Runtime;
using SignWeave.Core.IR;
using SignWeave.Generators.TypeScript;
using SignWeave.Templating;
using TsFile = SignWeave.Generators.TypeScript.EmittedFile;

namespace SignWeave.Generators.React.Emitters;

internal static class HooksEmitter
{
    public static IReadOnlyList<TsFile> EmitAll(Model model, GeneratorOptions options)
    {
        var files = new List<TsFile>();
        if (!ClientEntry.Has(model))
            return files;

        // The context of the entry point (#88, ADR 0037), which the other hooks take their client
        // from when they are called without an adapter or a URL.
        var root = ClientEntry.RootName(model);
        files.Add(EmitEntryHook(root, model.Rest.Count > 0, options));

        if (options.RestWrappers)
        {
            foreach (var resource in model.Rest)
                files.Add(EmitRestHook(resource, root, options));
        }

        foreach (var hub in model.Hubs)
            files.Add(EmitHubHook(hub, root, options));

        return files;
    }

    /// <summary>What <c>use&lt;Root&gt;Client()</c> and the hooks that need the client say where no provider is above them.</summary>
    private static string NoClient(string root, string? caller = null)
        => $"{caller ?? $"use{root}Client"}() found no {root}Client: render the component inside <{root}ClientProvider client={{create{root}Client({{ baseUrl }})}}>.";

    private static TsFile EmitEntryHook(string root, bool hasRest, GeneratorOptions options)
    {
        var template = TemplateLoader.Load("hook_entry");
        var (ctx, so) = BuildContext(options, root);
        // The helpers and types of a result (#292), as client.ts exports them.
        so["runtime_exports"] = hasRest ? RuntimeNames.Exports("../runtime/http-adapter") : "";
        return new TsFile($"hooks/use{root}Client.ts", template.Render(ctx));
    }

    private static TsFile EmitRestHook(RestResource resource, string root, GeneratorOptions options)
    {
        var template = TemplateLoader.Load("hook_rest");
        var (ctx, so) = BuildContext(options, root);
        so["resource_name"] = resource.Name;
        so["no_client_rest"] = NoClient(root, $"use{resource.Name}Client");
        so["member"] = ClientEntry.MemberName(resource.Name);
        var rendered = template.Render(ctx);
        return new TsFile($"hooks/use{resource.Name}Client.ts", rendered);
    }

    private static TsFile EmitHubHook(HubContract hub, string root, GeneratorOptions options)
    {
        var template = TemplateLoader.Load("hook_hub");
        var (ctx, so) = BuildContext(options, root);
        so["hub_name"] = hub.Name;
        so["no_client_hub"] = NoClient(root, $"use{hub.Name}Hub");
        so["member"] = ClientEntry.MemberName(hub.Name);
        so["connect_doc"] = HubAuthorizationDocs.Connect(hub,
            "Pass accessTokenFactory, or give the provided client one for the shared connection. Without a valid token the server refuses the connection: error then holds the error, and refusedStatus(error) from hub-client is 401, or 403 for a user that fails a requirement.") ?? "";
        var rendered = template.Render(ctx);
        return new TsFile($"hooks/use{hub.Name}Hub.ts", rendered);
    }

    private static (TemplateContext Ctx, ScriptObject So) BuildContext(GeneratorOptions options, string root)
    {
        var ctx = TemplateContexts.Create();
        var so = new ScriptObject();
        so["banner"] = options.EmitBanner;
        so["generator_version"] = options.GeneratorVersion;
        so["ir_version"] = options.IrVersion;
        so["root"] = root;
        so["no_client"] = NoClient(root);
        ctx.PushGlobal(so);
        return (ctx, so);
    }
}
