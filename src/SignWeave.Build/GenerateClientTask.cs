using Microsoft.Build.Framework;
using SignWeave.Config;
using SignWeave.Output;
using SignWeave.Roslyn.Extraction;

namespace SignWeave.Build;

public sealed class GenerateClientTask : Microsoft.Build.Utilities.Task, ICancelableTask
{
    private readonly CancellationTokenSource _cancelled = new();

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

    /// <summary>
    /// Every file this run generated, written or left as it was, and the manifest, as full paths.
    /// The targets record them in the stamp, so that a later build regenerates when one is gone (#75).
    /// </summary>
    [Output] public ITaskItem[] GeneratedFiles { get; private set; } = [];

    /// <summary>
    /// A file the warnings are appended to instead of being logged; <see cref="ReportWarningsTask"/>
    /// logs them, in every build, so a build that skips the generation reports them as well (#75).
    /// </summary>
    public string? WarningsFile { get; set; }

    /// <summary>MSBuild calls this when the build is cancelled, e.g. with Ctrl+C (#453), on another thread than <see cref="Execute"/>.</summary>
    public void Cancel() => _cancelled.Cancel();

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

            // Says that this build extracts, which an up-to-date build skips (#75).
            Log.LogMessage(MessageImportance.Normal, "SignWeave: generating '{0}' from {1} into {2}", Target, BackendProject, outputDir);

            var sourceName = Path.GetFileNameWithoutExtension(BackendProject);
            var version = ToolVersion.Current;

            var extraction = SymbolExtractor.ExtractFromProjectAsync(BackendProject, new ExtractionOptions
            {
                GeneratorVersion = version,
                SourceProjectName = sourceName,
                Target = Target,
                Config = config,
            }, _cancelled.Token).GetAwaiter().GetResult();
            _cancelled.Token.ThrowIfCancellationRequested();

            // With a warnings file the targets log the warnings, also in a build that skips the
            // generation (#75); without one they are logged here.
            if (!string.IsNullOrWhiteSpace(WarningsFile))
                GeneratorWarnings.Append(WarningsFile, BackendProject, extraction.Diagnostics);
            else
                LogDiagnostics(extraction.Diagnostics);

            var (rootNamespace, clientName) = DotNetNames.Resolve(
                RootNamespace, ClientName, DotNetTargetOptions.From(consumer));

            var files = TargetRouter.Route(adapter, extraction.Model, new RouteOptions
            {
                SourceProjectName = sourceName,
                GeneratorVersion = version,
                RootNamespace = rootNamespace,
                ClientName = clientName,
                RestWrappers = WrapperTargetOptions.From(consumer).RestWrappers,
                TanStackQuery = WrapperTargetOptions.From(consumer).TanStackQuery,
                DotNet = DotNetTargetOptions.From(consumer),
            });

            // Idempotent: unchanged files and an unchanged manifest are not rewritten. Files the
            // previous run generated but this one doesn't are deleted (ADR 0024).
            var result = GeneratedOutput.Write(outputDir, files, version, skipUnchanged: true);
            var root = Path.GetFullPath(outputDir);
            GeneratedFiles = files.Select(f => f.RelativePath).Append(GeneratedOutput.ManifestFileName)
                .Select(p => (ITaskItem)new Microsoft.Build.Utilities.TaskItem(Path.GetFullPath(Path.Combine(root, p))))
                .ToArray();
            foreach (var path in result.Written)
                Log.LogMessage(MessageImportance.Normal, "SignWeave wrote {0}", path);
            foreach (var path in result.Deleted)
                Log.LogMessage(MessageImportance.Normal, "SignWeave deleted {0}", path);
            foreach (var (path, error) in result.NotDeleted)
                Log.LogMessage(MessageImportance.High, "SignWeave could not delete stale file {0}: {1} The next build tries again.", path, error);

            return !Log.HasLoggedErrors;
        }
        catch (Exception e) when (e is OperationCanceledException or UnreadableBackendException && _cancelled.IsCancellationRequested)
        {
            // MSBuild reports the cancelled build itself. Nothing was written.
            Log.LogMessage(MessageImportance.High, "SignWeave: cancelled, nothing was generated for '{0}'.", Target);
            return false;
        }
        catch (UnreadableBackendException ex)
        {
            // Each with its code (#260); the target writes no stamp, so the next build runs again.
            foreach (var error in ex.Errors)
            {
                Log.LogError(
                    subcategory: "SignWeave", errorCode: error.Code, helpKeyword: null, file: BackendProject,
                    lineNumber: 0, columnNumber: 0, endLineNumber: 0, endColumnNumber: 0, message: "{0}", error.Text);
            }
            return false;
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
    /// <c>MSBuildWarningsAsErrors</c> and <c>MSBuildWarningsAsMessages</c> apply to it; an info as a
    /// message with its code (ADR 0039).
    /// </summary>
    internal void LogDiagnostics(IEnumerable<SignWeave.Core.Diagnostics.SignWeaveDiagnostic> diagnostics)
    {
        foreach (var diagnostic in diagnostics)
        {
            // An info is a message with its code, which never fails a build (ADR 0039).
            if (diagnostic.IsInfo)
            {
                Log.LogMessage(
                    subcategory: "SignWeave", code: diagnostic.Code, helpKeyword: null, file: BackendProject,
                    lineNumber: 0, columnNumber: 0, endLineNumber: 0, endColumnNumber: 0,
                    importance: MessageImportance.High, message: "{0}", diagnostic.Text);
                continue;
            }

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
