using Scriban.Runtime;
using SignWeave.Core.IR;
using SignWeave.Templating;

namespace SignWeave.Generators.DotNet.Emitters;

/// <summary>
/// Emits <c>Internal/Polyfills.cs</c> with the polyfills needed by the
/// generated client when targeting <c>netstandard2.0</c>. v1: always emits
/// <c>System.Runtime.CompilerServices.IsExternalInit</c> because positional
/// records use init-only setters.
/// </summary>
internal static class PolyfillsEmitter
{
    public static EmittedFile Emit(Model model, GeneratorOptions options)
    {
        var body =
            "namespace System.Runtime.CompilerServices\n"
            + "{\n"
            + "    internal static class IsExternalInit\n"
            + "    {\n"
            + "    }\n"
            + "}\n";

        var template = TemplateLoader.Load("polyfills");

        var ctx = TemplateContexts.Create();
        var so = new ScriptObject();
        so["banner"] = options.EmitBanner;
        so["generator_version"] = options.GeneratorVersion;
        so["ir_version"] = options.IrVersion;
        so["body"] = body;
        ctx.PushGlobal(so);

        return new EmittedFile("Internal/Polyfills.cs", template.Render(ctx));
    }
}
