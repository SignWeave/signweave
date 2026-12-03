using SignWeave.Config;
using SignWeave.Core.IR;
using TsGen = SignWeave.Generators.TypeScript.TypeScriptGenerator;
using TsOptions = SignWeave.Generators.TypeScript.GeneratorOptions;
using DotNetGen = SignWeave.Generators.DotNet.DotNetGenerator;
using DotNetOptions = SignWeave.Generators.DotNet.GeneratorOptions;
using VueGen = SignWeave.Generators.Vue.VueGenerator;
using VueOptions = SignWeave.Generators.Vue.GeneratorOptions;
using ReactGen = SignWeave.Generators.React.ReactGenerator;
using ReactOptions = SignWeave.Generators.React.GeneratorOptions;

namespace SignWeave.Build;

internal sealed record RouteOptions
{
    public required string SourceProjectName { get; init; }
    public required string IrVersion { get; init; }
    public required string GeneratorVersion { get; init; }
    public string? RootNamespace { get; init; }
    public string? ClientName { get; init; }

    /// <summary>The <c>restWrappers</c> target option of the vue and react adapters.</summary>
    public bool RestWrappers { get; init; } = true;

    /// <summary>The <c>tanstackQuery</c> target option of the vue and react adapters (ADR 0041).</summary>
    public bool TanStackQuery { get; init; }

    /// <summary>The <c>packageVersions</c> and <c>centralPackageManagement</c> target options of the dotnet adapter (#127).</summary>
    public DotNetTargetOptions DotNet { get; init; } = new();
}

internal static class TargetRouter
{
    public static IReadOnlyList<(string RelativePath, string Contents)> Route(
        string target, Model model, RouteOptions options)
    {
        return target switch
        {
            Adapters.TypeScript => TsGen.Generate(model, new TsOptions
            {
                IrVersion = options.IrVersion,
                GeneratorVersion = options.GeneratorVersion,
                Target = "typescript",
            }).Select(f => (f.RelativePath, f.Contents)).ToList(),

            Adapters.Vue => VueGen.Generate(model, new VueOptions
            {
                IrVersion = options.IrVersion,
                GeneratorVersion = options.GeneratorVersion,
                RestWrappers = options.RestWrappers,
                TanStackQuery = options.TanStackQuery,
            }).Select(f => (f.RelativePath, f.Contents)).ToList(),

            Adapters.React => ReactGen.Generate(model, new ReactOptions
            {
                IrVersion = options.IrVersion,
                GeneratorVersion = options.GeneratorVersion,
                RestWrappers = options.RestWrappers,
                TanStackQuery = options.TanStackQuery,
            }).Select(f => (f.RelativePath, f.Contents)).ToList(),

            Adapters.DotNet => DotNetGen.Generate(model, new DotNetOptions
            {
                IrVersion = options.IrVersion,
                GeneratorVersion = options.GeneratorVersion,
                RootNamespace = options.RootNamespace ?? $"{options.SourceProjectName}.Client",
                ClientName = options.ClientName,
                PackageVersions = options.DotNet.PackageVersions,
                CentralPackageManagement = options.DotNet.CentralPackageManagement,
            }).Select(f => (f.RelativePath, f.Contents)).ToList(),

            _ => throw new ArgumentException($"Unknown target '{target}'. Supported: typescript, dotnet, vue, react.", nameof(target)),
        };
    }
}
