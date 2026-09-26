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
}

internal static class TargetRouter
{
    public static IReadOnlyList<(string RelativePath, string Contents)> Route(
        string target, Model model, RouteOptions options)
    {
        return target switch
        {
            "typescript" => TsGen.Generate(model, new TsOptions
            {
                IrVersion = options.IrVersion,
                GeneratorVersion = options.GeneratorVersion,
                Target = "typescript",
            }).Select(f => (f.RelativePath, f.Contents)).ToList(),

            "vue" => VueGen.Generate(model, new VueOptions
            {
                IrVersion = options.IrVersion,
                GeneratorVersion = options.GeneratorVersion,
            }).Select(f => (f.RelativePath, f.Contents)).ToList(),

            "react" => ReactGen.Generate(model, new ReactOptions
            {
                IrVersion = options.IrVersion,
                GeneratorVersion = options.GeneratorVersion,
            }).Select(f => (f.RelativePath, f.Contents)).ToList(),

            "dotnet" => DotNetGen.Generate(model, new DotNetOptions
            {
                IrVersion = options.IrVersion,
                GeneratorVersion = options.GeneratorVersion,
                RootNamespace = options.RootNamespace ?? $"{options.SourceProjectName}.Client",
                ClientName = options.ClientName,
            }).Select(f => (f.RelativePath, f.Contents)).ToList(),

            _ => throw new ArgumentException($"Unknown target '{target}'. Supported: typescript, dotnet, vue, react.", nameof(target)),
        };
    }
}
