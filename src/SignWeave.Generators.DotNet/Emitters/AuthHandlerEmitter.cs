using Scriban;
using Scriban.Runtime;
using SignWeave.Core.IR;

namespace SignWeave.Generators.DotNet.Emitters;

internal static class AuthHandlerEmitter
{
    public static EmittedFile Emit(Model model, GeneratorOptions options)
    {
        var template = TemplateLoader.Load("auth_handler");

        var ctx = new TemplateContext();
        var so = new ScriptObject();
        so["banner"] = options.EmitBanner;
        so["generator_version"] = options.GeneratorVersion;
        so["ir_version"] = options.IrVersion;
        so["root_namespace"] = options.RootNamespace;
        ctx.PushGlobal(so);

        return new EmittedFile("Auth/BearerTokenDelegatingHandler.cs", template.Render(ctx));
    }
}
