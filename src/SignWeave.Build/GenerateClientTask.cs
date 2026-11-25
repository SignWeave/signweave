using System.Reflection;
using Microsoft.Build.Framework;
using SignWeave.Config;
using SignWeave.Output;
using SignWeave.Roslyn.Extraction;

namespace SignWeave.Build;

public sealed class GenerateClientTask : Microsoft.Build.Utilities.Task
{
    [Required] public string BackendProject { get; set; } = "";

    /// <summary>A consumer from <see cref="Config"/>, or an adapter id (ADR 0022).</summary>
    [Required] public string Target { get; set; } = "";

    /// <summary>Output directory. Empty: the consumer's configured <c>output</c>, else <see cref="DefaultOutputDir"/>.</summary>
    public string? OutputDir { get; set; }

    /// <summary>Where to write when neither <see cref="OutputDir"/> nor the config sets an output.</summary>
    public string? DefaultOutputDir { get; set; }

    public string? Config { get; set; }
    public string? RootNamespace { get; set; }
    public string? ClientName { get; set; }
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

        if (!string.IsNullOrWhiteSpace(RootNamespace) && !CSharpNames.IsValidNamespace(RootNamespace))
        {
            Log.LogError(
                "SignWeave: SignWeaveBackend RootNamespace metadata '{0}' is not a valid C# namespace. "
                + "Use dot-separated identifiers that are not C# keywords, e.g. 'MyApp.Client'.",
                RootNamespace);
            return false;
        }

        if (!string.IsNullOrWhiteSpace(ClientName) && !CSharpNames.IsValidIdentifier(ClientName))
        {
            Log.LogError(
                "SignWeave: SignWeaveBackend ClientName metadata '{0}' is not a valid C# identifier. "
                + "Use a single identifier without dots that is not a C# keyword, e.g. 'MyApp'.",
                ClientName);
            return false;
        }

        try
        {
            SignWeaveConfig? config = null;
            if (!string.IsNullOrWhiteSpace(Config))
            {
                config = ConfigLoader.Load(Config);
            }

            // GeneratorTarget names a consumer of the config, or an adapter (ADR 0022).
            var consumer = config?.FindTarget(Target);
            var adapter = consumer?.ResolvedAdapter ?? Target;
            if (!Adapters.IsKnown(adapter))
            {
                Log.LogError(config is null
                    ? $"SignWeave: GeneratorTarget '{Target}' is not an adapter ({string.Join(", ", Adapters.All)}); a consumer name needs Config metadata."
                    : $"SignWeave: GeneratorTarget '{Target}' is neither a consumer in {Config} "
                      + $"({string.Join(", ", config.Targets.Select(t => t.Name))}) nor an adapter ({string.Join(", ", Adapters.All)}).");
                return false;
            }

            var outputDir = !string.IsNullOrWhiteSpace(OutputDir) ? OutputDir
                : consumer?.Output is { } output ? Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(Config!))!, output))
                : !string.IsNullOrWhiteSpace(DefaultOutputDir) ? DefaultOutputDir
                : null;
            if (outputDir is null)
            {
                Log.LogError($"SignWeave: no output directory for '{Target}'. Set OutputDir metadata, or 'output' in the config.");
                return false;
            }

            var sourceName = Path.GetFileNameWithoutExtension(BackendProject);
            // Package version (e.g. 1.0.0-alpha.2) without build metadata; AssemblyVersion is pinned to 1.0.0.0.
            var version = typeof(GenerateClientTask).Assembly
                    .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
                ?? typeof(GenerateClientTask).Assembly.GetName().Version?.ToString(3)
                ?? "0.0.0";

            var extraction = SymbolExtractor.ExtractFromProjectAsync(BackendProject, new ExtractionOptions
            {
                IrVersion = IrVersion,
                GeneratorVersion = version,
                SourceProjectName = sourceName,
                Target = Target,
                Config = config,
            }).GetAwaiter().GetResult();

            LogDiagnostics(extraction.Diagnostics);

            var (rootNamespace, clientName) = DotNetNames.Resolve(
                RootNamespace, ClientName, DotNetTargetOptions.From(consumer));

            var files = TargetRouter.Route(adapter, extraction.Model, new RouteOptions
            {
                SourceProjectName = sourceName,
                IrVersion = IrVersion,
                GeneratorVersion = version,
                RootNamespace = rootNamespace,
                ClientName = clientName,
                RestWrappers = WrapperTargetOptions.From(consumer).RestWrappers,
                DotNet = DotNetTargetOptions.From(consumer),
            });

            // Idempotent: unchanged files and an unchanged manifest are not rewritten. Files the
            // previous run generated but this one doesn't are deleted (ADR 0024).
            var result = GeneratedOutput.Write(outputDir, files, skipUnchanged: true);
            foreach (var path in result.Written)
                Log.LogMessage(MessageImportance.Normal, "SignWeave wrote {0}", path);
            foreach (var path in result.Deleted)
                Log.LogMessage(MessageImportance.Normal, "SignWeave deleted {0}", path);
            foreach (var (path, error) in result.NotDeleted)
                Log.LogMessage(MessageImportance.High, "SignWeave could not delete stale file {0}: {1} The next build tries again.", path, error);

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

    /// <summary>
    /// Logs each diagnostic as an MSBuild warning carrying its code (ADR 0021), so
    /// <c>MSBuildWarningsAsErrors</c> and <c>MSBuildWarningsAsMessages</c> apply to it.
    /// </summary>
    internal void LogDiagnostics(IEnumerable<SignWeave.Core.Diagnostics.SignWeaveDiagnostic> diagnostics)
    {
        foreach (var diagnostic in diagnostics)
        {
            Log.LogWarning(
                subcategory: "SignWeave",
                warningCode: diagnostic.Code,
                helpKeyword: null,
                file: BackendProject,
                lineNumber: 0,
                columnNumber: 0,
                endLineNumber: 0,
                endColumnNumber: 0,
                message: "{0}",
                diagnostic.Text);
        }
    }
}
