using Scriban;
using Scriban.Runtime;
using SignWeave.Core.IR;

namespace SignWeave.Generators.DotNet.Emitters;

internal static class ReadmeEmitter
{
    public static EmittedFile Emit(Model model, GeneratorOptions options)
    {
        var template = TemplateLoader.Load("readme");

        var ctx = new TemplateContext();
        var so = new ScriptObject();
        so["root_namespace"] = options.RootNamespace;
        so["generator_version"] = options.GeneratorVersion;
        so["ir_version"] = options.IrVersion;
        ctx.PushGlobal(so);

        return new EmittedFile("README.md", template.Render(ctx));
    }
}
