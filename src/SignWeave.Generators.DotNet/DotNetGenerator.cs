using SignWeave.Core.IR;
using SignWeave.Generators.DotNet.Emitters;

namespace SignWeave.Generators.DotNet;

/// <summary>
/// Public entry for the .NET adapter. Takes a SignWeave IR
/// <see cref="Model"/> and emits the full set of generated .NET files:
/// the csproj, sidecar Directory.Build.props + NuGet.config that isolate
/// the generated project from inherited consumer-repo properties and
/// machine-global package feeds, contracts, REST clients, hub clients,
/// polyfills, README.
/// </summary>
public static class DotNetGenerator
{
    public static IReadOnlyList<EmittedFile> Generate(Model model, GeneratorOptions options)
    {
        // A member of the framework's problem types that the server may leave out is null here (#343).
        model = FrameworkProblems.WithOmittedMembersNullable(model);
        // So is a member of a problem of the backend's own that the problem writer drops (#352).
        model = DroppedMembers.WithDroppedMembersNullable(model);
        // The T? of a "where T : struct" keeps its null, whatever stands for T (#477).
        model = ValueTypeParameters.Apply(model);
        // Two clients of one kind never share a name (#318).
        model = ClientNames.Distinct(model);
        EmittedFile[] files =
        [
            CsprojEmitter.Emit(model, options),
            DirectoryBuildPropsEmitter.Emit(model, options),
            NuGetConfigEmitter.Emit(model, options),
            GlobalUsingsEmitter.Emit(model, options),
            ContractsEmitter.Emit(model, options),
            OptionsEmitter.Emit(model, options),
            HubClientEmitter.Emit(model, options),
            FacadeEmitter.Emit(model, options),
            DiExtensionsEmitter.Emit(model, options),
            PolyfillsEmitter.Emit(model, options),
            ReadmeEmitter.Emit(model, options),
        ];
        // Only with a REST client: the file would be a namespace with nothing in it (#224,
        // ADR 0024). The façade keeps its empty Rest group, like its Hubs group without hubs.
        if (model.Rest.Count > 0)
            files = [.. files, RestClientEmitter.Emit(model, options)];
        // The base of the results and the exception they throw (#297), with REST only.
        if (ApiResultEmitter.IsNeeded(model))
            files = [.. files, ApiResultEmitter.Emit(model, options)];
        // Only a client with downloads gets FileResponse, only one with forms Forms.cs (ADR 0024, ADR 0026).
        if (FileResponseEmitter.IsNeeded(model))
            files = [.. files, FileResponseEmitter.Emit(options)];
        if (FormsEmitter.IsNeeded(model))
            files = [.. files, FormsEmitter.Emit(options)];
        // Only a client whose backend writes PascalCase names gets the policy for them (#238).
        if (NamingPolicies.NeedsPascalCase(model))
            files = [.. files, NamingPolicies.EmitPascalCase(options)];
        return files;
    }
}
