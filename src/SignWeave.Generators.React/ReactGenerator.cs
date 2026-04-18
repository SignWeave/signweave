using SignWeave.Core.IR;
using SignWeave.Generators.React.Emitters;
using TsGenerator = SignWeave.Generators.TypeScript.TypeScriptGenerator;
using TsOptions = SignWeave.Generators.TypeScript.GeneratorOptions;

namespace SignWeave.Generators.React;

/// <summary>
/// Public entry for the React adapter. Emits everything the TypeScript
/// adapter emits, plus React 18+ hooks that wrap the generated REST + Hub
/// clients for function-component consumption.
/// </summary>
public static class ReactGenerator
{
    public static IReadOnlyList<TypeScript.EmittedFile> Generate(Model model, GeneratorOptions options)
    {
        var tsOptions = new TsOptions
        {
            IrVersion = options.IrVersion,
            GeneratorVersion = options.GeneratorVersion,
            Target = "react",
            EmitBanner = options.EmitBanner,
        };

        var tsFiles = TsGenerator.Generate(model, tsOptions);
        var hooks = HooksEmitter.EmitAll(model, options);

        var all = new List<TypeScript.EmittedFile>(tsFiles.Count + hooks.Count);
        all.AddRange(tsFiles);
        all.AddRange(hooks);
        return all;
    }
}
