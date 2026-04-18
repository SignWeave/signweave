using SignWeave.Cli.Cli;
using SignWeave.Generators.TypeScript;
using SignWeave.Roslyn.Extraction;

namespace SignWeave.Cli.Commands;

internal static class GenerateCommand
{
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

        if (!string.Equals(options.Target, "typescript", StringComparison.Ordinal))
        {
            stderr.WriteLine($"error: target '{options.Target}' is not supported. v1 only supports 'typescript'.");
            return 1;
        }

        try
        {
            var version = ToolVersion();
            var extraction = await SymbolExtractor.ExtractFromProjectAsync(options.Project, new ExtractionOptions
            {
                IrVersion = "0.1.0",
                GeneratorVersion = version,
                SourceProjectName = Path.GetFileNameWithoutExtension(options.Project),
                Target = options.Target,
            });

            foreach (var warning in extraction.Warnings)
                stderr.WriteLine("warning: " + warning);

            var files = TypeScriptGenerator.Generate(extraction.Model, new GeneratorOptions
            {
                IrVersion = "0.1.0",
                GeneratorVersion = version,
                Target = options.Target,
            });

            Directory.CreateDirectory(options.Out);
            foreach (var file in files)
            {
                var fullPath = Path.Combine(options.Out, file.RelativePath);
                var dir = Path.GetDirectoryName(fullPath);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);

                await File.WriteAllTextAsync(fullPath, file.Contents);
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

    private static string ToolVersion()
        => typeof(GenerateCommand).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
}
