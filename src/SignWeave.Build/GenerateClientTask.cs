using Microsoft.Build.Framework;
using SignWeave.Config;
using SignWeave.Roslyn.Extraction;

namespace SignWeave.Build;

public sealed class GenerateClientTask : Microsoft.Build.Utilities.Task
{
    [Required] public string BackendProject { get; set; } = "";
    [Required] public string Target { get; set; } = "";
    [Required] public string OutputDir { get; set; } = "";
    public string? Config { get; set; }
    public string? RootNamespace { get; set; }
    public string IrVersion { get; set; } = "0.1.0";

    public override bool Execute()
    {
        if (string.IsNullOrWhiteSpace(BackendProject) || !File.Exists(BackendProject))
        {
            Log.LogError("SignWeave: BackendProject not found: '{0}'.", BackendProject);
            return false;
        }

        if (!string.IsNullOrWhiteSpace(Config) && !File.Exists(Config))
        {
            Log.LogError("SignWeave: Config file not found: '{0}'.", Config);
            return false;
        }

        try
        {
            SignWeaveConfig? config = null;
            if (!string.IsNullOrWhiteSpace(Config))
            {
                config = ConfigLoader.Load(Config);
            }

            var sourceName = Path.GetFileNameWithoutExtension(BackendProject);
            var version = typeof(GenerateClientTask).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

            var extraction = SymbolExtractor.ExtractFromProjectAsync(BackendProject, new ExtractionOptions
            {
                IrVersion = IrVersion,
                GeneratorVersion = version,
                SourceProjectName = sourceName,
                Target = Target,
                Config = config,
            }).GetAwaiter().GetResult();

            foreach (var warning in extraction.Warnings)
            {
                Log.LogWarning("SignWeave: {0}", warning);
            }

            var files = TargetRouter.Route(Target, extraction.Model, new RouteOptions
            {
                SourceProjectName = sourceName,
                IrVersion = IrVersion,
                GeneratorVersion = version,
                RootNamespace = string.IsNullOrWhiteSpace(RootNamespace) ? null : RootNamespace,
            });

            Directory.CreateDirectory(OutputDir);
            foreach (var (relativePath, contents) in files)
            {
                var fullPath = Path.Combine(OutputDir, relativePath);
                var dir = Path.GetDirectoryName(fullPath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                // Idempotent: skip if existing content matches.
                if (File.Exists(fullPath) && File.ReadAllText(fullPath) == contents)
                {
                    continue;
                }

                File.WriteAllText(fullPath, contents);
                Log.LogMessage(MessageImportance.Normal, "SignWeave wrote {0}", fullPath);
            }

            return !Log.HasLoggedErrors;
        }
        catch (ArgumentException ex)
        {
            Log.LogError("SignWeave: {0}", ex.Message);
            return false;
        }
        catch (Exception ex)
        {
            Log.LogErrorFromException(ex, showStackTrace: true, showDetail: true, file: BackendProject);
            return false;
        }
    }
}
