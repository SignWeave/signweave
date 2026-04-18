using SignWeave.Core.IR;
using SignWeave.Generators.DotNet.Emitters;

namespace SignWeave.Generators.DotNet;

/// <summary>
/// Public entry for the .NET adapter. Takes a SignWeave IR
/// <see cref="Model"/> and emits the full set of generated .NET files:
/// the csproj, a sidecar Directory.Build.props that isolates the generated
/// project from inherited consumer-repo properties, contracts, REST clients,
/// hub clients, polyfills, README.
/// </summary>
public static class DotNetGenerator
{
    public static IReadOnlyList<EmittedFile> Generate(Model model, GeneratorOptions options)
    {
        return new[]
        {
            CsprojEmitter.Emit(model, options),
            DirectoryBuildPropsEmitter.Emit(model, options),
            GlobalUsingsEmitter.Emit(model, options),
            ContractsEmitter.Emit(model, options),
            RestClientEmitter.Emit(model, options),
            HubClientEmitter.Emit(model, options),
            PolyfillsEmitter.Emit(model, options),
            ReadmeEmitter.Emit(model, options),
        };
    }
}
