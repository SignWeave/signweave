using SignWeave.Core.IR;
using SignWeave.Generators.Vue.Emitters;
using TsGenerator = SignWeave.Generators.TypeScript.TypeScriptGenerator;
using TsOptions = SignWeave.Generators.TypeScript.GeneratorOptions;

namespace SignWeave.Generators.Vue;

/// <summary>
/// Public entry for the Vue adapter. Emits everything the TypeScript adapter
/// emits, plus Vue 3 composables that wrap the generated REST + Hub clients
/// for <c>setup()</c>-style consumption.
/// </summary>
public static class VueGenerator
{
    public static IReadOnlyList<TypeScript.EmittedFile> Generate(Model model, GeneratorOptions options)
    {
        var tsOptions = new TsOptions
        {
            IrVersion = options.IrVersion,
            GeneratorVersion = options.GeneratorVersion,
            Target = "vue",
            EmitBanner = options.EmitBanner,
            ExportsQueries = options.TanStackQuery,
        };

        var tsFiles = TsGenerator.Generate(model, tsOptions);
        var composables = ComposablesEmitter.EmitAll(model, options);

        var all = new List<TypeScript.EmittedFile>(tsFiles.Count + composables.Count);
        all.AddRange(tsFiles);
        all.AddRange(composables);
        // The TanStack Query building blocks (ADR 0041), only with the option.
        if (options.TanStackQuery
            && TypeScript.Emitters.QueriesEmitter.Emit(model, TypeScript.Emitters.QueriesFramework.Vue, options.EmitBanner, options.GeneratorVersion, options.IrVersion) is { } queries)
        {
            all.Add(queries);
        }
        return all;
    }
}
