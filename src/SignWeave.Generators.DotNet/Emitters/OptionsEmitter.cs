using Scriban.Runtime;
using SignWeave.Core.IR;
using SignWeave.Templating;

namespace SignWeave.Generators.DotNet.Emitters;

internal static class OptionsEmitter
{
    public static EmittedFile Emit(Model model, GeneratorOptions options)
    {
        var template = TemplateLoader.Load("options");

        var projectName = Naming.ClientPrefix(model, options);
        var hubNames = model.Hubs.Select(h => h.Name).ToArray();

        var ctx = TemplateContexts.Create();
        var so = new ScriptObject();
        so["banner"] = options.EmitBanner;
        so["generator_version"] = options.GeneratorVersion;
        so["ir_version"] = options.IrVersion;
        so["root_namespace"] = options.RootNamespace;
        so["project_name"] = projectName;
        so["hub_names"] = hubNames;
        ctx.PushGlobal(so);

        return new EmittedFile($"Options/{projectName}ClientOptions.cs", template.Render(ctx));
    }
}
