using System.Reflection;
using SignWeave.Cli.Cli;
using SignWeave.Config;
using SignWeave.Roslyn.Extraction;
using TsGenerator = SignWeave.Generators.TypeScript.TypeScriptGenerator;
using TsOptions = SignWeave.Generators.TypeScript.GeneratorOptions;
using DotNetGenerator = SignWeave.Generators.DotNet.DotNetGenerator;
using DotNetOptions = SignWeave.Generators.DotNet.GeneratorOptions;
using VueGen = SignWeave.Generators.Vue.VueGenerator;
using VueOptions = SignWeave.Generators.Vue.GeneratorOptions;
using ReactGen = SignWeave.Generators.React.ReactGenerator;
using ReactOptions = SignWeave.Generators.React.GeneratorOptions;

namespace SignWeave.Cli.Commands;

internal static class GenerateCommand
{
    private static readonly string[] SupportedTargets = ["typescript", "dotnet", "vue", "react"];

    public static async Task<int> RunAsync(CliOptions options, TextWriter stdout, TextWriter stderr)
    {
        if (string.IsNullOrEmpty(options.Project))
        {
            stderr.WriteLine("error: --project is required.");
            return 1;
        }

        if (!File.Exists(options.Project))
        {
            stderr.WriteLine($"error: project file not found: {options.Project}");
            return 1;
        }

        if (!SupportedTargets.Contains(options.Target, StringComparer.Ordinal))
        {
            stderr.WriteLine($"error: target '{options.Target}' is not supported. Supported targets: {string.Join(", ", SupportedTargets)}.");
            return 1;
        }

        try
        {
            var version = ToolVersion();
            var sourceName = Path.GetFileNameWithoutExtension(options.Project);

            SignWeaveConfig? config = null;
            if (!string.IsNullOrEmpty(options.Config))
            {
                if (!File.Exists(options.Config))
                {
                    stderr.WriteLine($"error: config file not found: {options.Config}");
                    return 1;
                }
                config = ConfigLoader.Load(options.Config);
            }

            var extraction = await SymbolExtractor.ExtractFromProjectAsync(options.Project, new ExtractionOptions
            {
                IrVersion = "0.1.0",
                GeneratorVersion = version,
                SourceProjectName = sourceName,
                Target = options.Target,
                Config = config,
            });

            foreach (var warning in extraction.Warnings)
                stderr.WriteLine("warning: " + warning);

            var dotnetOptions = DotNetTargetOptions.From(config?.FindTarget(options.Target));

            var files = options.Target switch
            {
                "typescript" => TsGenerator.Generate(extraction.Model, new TsOptions
                {
                    IrVersion = "0.1.0",
                    GeneratorVersion = version,
                    Target = options.Target,
                }).Select(f => (f.RelativePath, f.Contents)).ToList(),

                "dotnet" => DotNetGenerator.Generate(extraction.Model, new DotNetOptions
                {
                    IrVersion = "0.1.0",
                    GeneratorVersion = version,
                    RootNamespace = dotnetOptions.RootNamespace ?? $"{sourceName}.Client",
                    ClientName = dotnetOptions.ClientName,
                }).Select(f => (f.RelativePath, f.Contents)).ToList(),

                "vue" => VueGen.Generate(extraction.Model, new VueOptions
                {
                    IrVersion = "0.1.0",
                    GeneratorVersion = version,
                }).Select(f => (f.RelativePath, f.Contents)).ToList(),

                "react" => ReactGen.Generate(extraction.Model, new ReactOptions
                {
                    IrVersion = "0.1.0",
                    GeneratorVersion = version,
                }).Select(f => (f.RelativePath, f.Contents)).ToList(),

                _ => throw new InvalidOperationException("unreachable — target already validated"),
            };

            Directory.CreateDirectory(options.Out);
            foreach (var (relativePath, contents) in files)
            {
                var fullPath = Path.Combine(options.Out, relativePath);
                var dir = Path.GetDirectoryName(fullPath);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);

                await File.WriteAllTextAsync(fullPath, contents);
                stdout.WriteLine("wrote " + fullPath);
            }

            return 0;
        }
        catch (Exception ex)
        {
            stderr.WriteLine("error: " + ex.Message);
            return 1;
        }
    }

    /// <summary>
    /// The package version (e.g. <c>1.0.0-alpha.2</c>) for the generated-file banner. The
    /// AssemblyVersion is pinned to 1.0.0.0 and would hide the pre-release; build metadata
    /// (<c>+sha</c>) is stripped so the output stays deterministic.
    /// </summary>
    private static string ToolVersion()
        => typeof(GenerateCommand).Assembly
               .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
               .InformationalVersion.Split('+')[0]
           ?? typeof(GenerateCommand).Assembly.GetName().Version?.ToString(3)
           ?? "0.0.0";
}
