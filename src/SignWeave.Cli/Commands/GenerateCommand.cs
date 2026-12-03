using System.Reflection;
using SignWeave.Cli.Cli;
using SignWeave.Cli.Diagnostics;
using SignWeave.Config;
using SignWeave.Core.Diagnostics;
using SignWeave.Output;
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
    private const string DefaultOut = "./generated";

    /// <summary>One consumer to generate: its name, its adapter, its config block and where it goes.</summary>
    private sealed record Job(string Name, string Adapter, TargetConfig? Block, string OutDir);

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

        // Also refused by the parser; this guards callers that build the options themselves.
        if (options.Check && options.UpdateWarningsBaseline)
        {
            stderr.WriteLine("error: " + CliParser.CheckWithUpdateBaseline);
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

            var jobs = PlanJobs(options, config, stderr);
            if (jobs is null)
                return 1;

            // One project load for every consumer (ADR 0022).
            var extractions = await SymbolExtractor.ExtractFromProjectAsync(options.Project, jobs.Select(job => new ExtractionOptions
            {
                IrVersion = "0.1.0",
                GeneratorVersion = version,
                SourceProjectName = sourceName,
                Target = job.Name,
                Config = config,
            }).ToList());

            // The consumers share the config and source warnings; report each warning once and gate
            // them together, so a failing gate writes nothing for any consumer.
            var diagnostics = extractions.SelectMany(e => e.Diagnostics).Distinct().ToList();
            if (!ApplyWarningPolicy(options, diagnostics, stdout, stderr))
                return 1;

            if (options.Check)
            {
                var outputs = jobs.Zip(extractions)
                    .Select(pair => (pair.First.OutDir, Files: Generate(pair.First, pair.Second, sourceName, version)))
                    .ToList();
                return Check(outputs, version, stdout, stderr);
            }

            foreach (var (job, extraction) in jobs.Zip(extractions))
            {
                // Writes the files and the output manifest, and deletes what the previous run
                // generated but this one doesn't (ADR 0024).
                var result = GeneratedOutput.Write(job.OutDir, Generate(job, extraction, sourceName, version), skipUnchanged: false);
                foreach (var path in result.Written)
                    stdout.WriteLine("wrote " + path);
                foreach (var path in result.Deleted)
                    stdout.WriteLine("deleted " + path);
                foreach (var (path, error) in result.NotDeleted)
                    stderr.WriteLine($"info: could not delete stale file {path}: {error} The next run tries again.");
            }

            return 0;
        }
        catch (UnreadableBackendException ex)
        {
            return BackendErrors.Report(ex, stderr);
        }
        catch (Exception ex)
        {
            stderr.WriteLine("error: " + ex.Message);
            return 1;
        }
    }

    /// <summary>
    /// Decides which consumers this run generates and where to (ADR 0022). Returns null after
    /// reporting an error.
    /// </summary>
    private static List<Job>? PlanJobs(CliOptions options, SignWeaveConfig? config, TextWriter stderr)
    {
        var configDir = options.Config is null ? null : Path.GetDirectoryName(Path.GetFullPath(options.Config));
        string OutOf(TargetConfig? block) => options.Out
            ?? (block?.Output is { } output ? Path.GetFullPath(Path.Combine(configDir!, output)) : DefaultOut);

        if (options.Target is { } name)
        {
            var block = config?.FindTarget(name);
            if (block is null && !Adapters.IsKnown(name))
            {
                var adapters = string.Join(", ", Adapters.All);
                stderr.WriteLine(config is null
                    ? $"error: target '{name}' is not supported. Supported adapters: {adapters}; a consumer name needs --config."
                    : $"error: target '{name}' is not supported: it is neither a consumer in {options.Config} "
                      + $"({string.Join(", ", config.Targets.Select(t => t.Name))}) nor an adapter ({adapters}).");
                return null;
            }
            return [new Job(name, block?.ResolvedAdapter ?? name, block, OutOf(block))];
        }

        if (config is null || config.Targets.Count == 0)
            return [new Job(Adapters.TypeScript, Adapters.TypeScript, null, options.Out ?? DefaultOut)];

        if (config.Targets.Count == 1)
        {
            var only = config.Targets[0];
            return [new Job(only.Name!, only.ResolvedAdapter!, only, OutOf(only))];
        }

        // Several consumers: each goes to its own configured output.
        if (options.Out is not null)
        {
            stderr.WriteLine(
                $"error: --out takes one target, but {options.Config} configures {config.Targets.Count}. "
                + "Pass --target <name> with --out, or set 'output' per target and omit --out.");
            return null;
        }

        var withoutOutput = config.Targets.Where(t => string.IsNullOrWhiteSpace(t.Output)).Select(t => $"'{t.Name}'").ToList();
        if (withoutOutput.Count > 0)
        {
            stderr.WriteLine(
                $"error: generating every target needs an 'output' per target; {string.Join(", ", withoutOutput)} has none. "
                + "Set it in the config, or pass --target <name> --out <dir>.");
            return null;
        }

        var jobs = config.Targets.Select(t => new Job(t.Name!, t.ResolvedAdapter!, t, OutOf(t))).ToList();
        var shared = jobs.GroupBy(j => j.OutDir, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
        if (shared is not null)
        {
            stderr.WriteLine($"error: targets {string.Join(", ", shared.Select(j => $"'{j.Name}'"))} share the output {shared.Key}; give each its own.");
            return null;
        }
        return jobs;
    }

    /// <summary>
    /// <c>--check</c> (#198, ADR 0024): compares every consumer's output folder with what the run
    /// would write, lists the differing files on stdout and writes nothing. Returns the exit code.
    /// </summary>
    private static int Check(
        IReadOnlyList<(string OutDir, List<(string RelativePath, string Contents)> Files)> outputs,
        string version, TextWriter stdout, TextWriter stderr)
    {
        var all = new List<OutputDifference>();
        foreach (var (outDir, files) in outputs)
        {
            var differences = GeneratedOutput.Compare(outDir, files);
            if (differences.Count == 0)
            {
                // The manifest is one of the compared files.
                stdout.WriteLine($"up to date: {Path.GetFullPath(outDir)} ({files.Count + 1} files)");
                continue;
            }

            foreach (var difference in differences)
            {
                stdout.WriteLine(difference.Kind switch
                {
                    OutputDifferenceKind.Missing => "missing " + difference.Path,
                    OutputDifferenceKind.Stale => "stale " + difference.Path,
                    OutputDifferenceKind.BannerOnly => $"changed {difference.Path} (only the line that names the tool version)",
                    OutputDifferenceKind.LineEndingsOnly => $"changed {difference.Path} (only line endings: CRLF on disk, LF generated)",
                    _ => "changed " + difference.Path,
                });
            }
            all.AddRange(differences);
        }

        if (all.Count == 0)
            return 0;

        var missing = all.Count(d => d.Kind == OutputDifferenceKind.Missing);
        var stale = all.Count(d => d.Kind == OutputDifferenceKind.Stale);
        var lineEndings = all.Count(d => d.Kind == OutputDifferenceKind.LineEndingsOnly);

        if (all.All(d => d.Kind == OutputDifferenceKind.BannerOnly))
        {
            stderr.WriteLine(
                $"info: every differing file differs only in the line that names the tool version. This is SignWeave {version}; "
                + "the files were most likely written by another version. Use the same version everywhere, or regenerate with this one.");
        }
        if (lineEndings > 0)
        {
            stderr.WriteLine(
                $"info: {lineEndings} file(s) differ only in line endings. Generated files have LF; git's core.autocrlf is the usual "
                + "cause of CRLF on disk. A .gitattributes line with 'eol=lf' for the generated folder keeps them as written.");
        }
        stderr.WriteLine(
            $"error: {all.Count} generated file(s) out of date ({all.Count - missing - stale} changed, {missing} missing, {stale} stale); "
            + "nothing was written. Run the same command without --check and commit the result.");
        return 1;
    }

    private static List<(string RelativePath, string Contents)> Generate(Job job, ExtractionResult extraction, string sourceName, string version)
    {
        var dotnetOptions = DotNetTargetOptions.From(job.Block);
        var wrapperOptions = WrapperTargetOptions.From(job.Block);
        return job.Adapter switch
        {
            Adapters.TypeScript => TsGenerator.Generate(extraction.Model, new TsOptions
            {
                IrVersion = "0.1.0",
                GeneratorVersion = version,
                Target = job.Name,
            }).Select(f => (f.RelativePath, f.Contents)).ToList(),

            Adapters.DotNet => DotNetGenerator.Generate(extraction.Model, new DotNetOptions
            {
                IrVersion = "0.1.0",
                GeneratorVersion = version,
                RootNamespace = dotnetOptions.RootNamespace ?? $"{sourceName}.Client",
                ClientName = dotnetOptions.ClientName,
                PackageVersions = dotnetOptions.PackageVersions,
                CentralPackageManagement = dotnetOptions.CentralPackageManagement,
            }).Select(f => (f.RelativePath, f.Contents)).ToList(),

            Adapters.Vue => VueGen.Generate(extraction.Model, new VueOptions
            {
                IrVersion = "0.1.0",
                GeneratorVersion = version,
                RestWrappers = wrapperOptions.RestWrappers,
                TanStackQuery = wrapperOptions.TanStackQuery,
            }).Select(f => (f.RelativePath, f.Contents)).ToList(),

            Adapters.React => ReactGen.Generate(extraction.Model, new ReactOptions
            {
                IrVersion = "0.1.0",
                GeneratorVersion = version,
                RestWrappers = wrapperOptions.RestWrappers,
                TanStackQuery = wrapperOptions.TanStackQuery,
            }).Select(f => (f.RelativePath, f.Contents)).ToList(),

            _ => throw new InvalidOperationException($"unreachable: adapter '{job.Adapter}' was validated"),
        };
    }

    /// <summary>
    /// Reports the run's warnings and applies <c>--warnings-as-errors</c> / <c>--warnings-baseline</c>
    /// (ADR 0021). Returns false when the run must fail before anything is written.
    /// </summary>
    private static bool ApplyWarningPolicy(
        CliOptions options, IReadOnlyList<SignWeaveDiagnostic> diagnostics, TextWriter stdout, TextWriter stderr)
    {
        if (options.UpdateWarningsBaseline && options.WarningsBaseline is { } target)
        {
            File.WriteAllText(target, WarningsBaseline.Format(diagnostics));
            stdout.WriteLine($"wrote warnings baseline {target} ({diagnostics.Where(d => !d.IsInfo).Select(d => (d.Code, d.Subject)).Distinct().Count()} entries)");
        }

        // A baseline that was just written is read back like any other, so the warnings in it are
        // accepted whatever else is set: without one, --warnings-as-errors rejected them all (#178).
        IReadOnlyList<BaselineEntry>? baseline = null;
        if (options.WarningsBaseline is { } path)
        {
            if (!File.Exists(path))
            {
                stderr.WriteLine($"error: warnings baseline not found: {path}");
                return false;
            }
            baseline = WarningsBaseline.Parse(File.ReadAllLines(path));
        }

        var gate = DiagnosticGate.Evaluate(diagnostics, options.WarningsAsErrors, baseline);
        foreach (var info in gate.Infos)
            stderr.WriteLine($"info {info}");
        foreach (var accepted in gate.Accepted)
            stderr.WriteLine($"warning {accepted}");
        foreach (var rejected in gate.Rejected)
            stderr.WriteLine($"error {rejected}");
        foreach (var stale in gate.Stale)
        {
            // An info is not checked against the baseline, so its entry is no stale warning (ADR 0039);
            // an error fails the run before the baseline is read (#260).
            var severity = DiagnosticCatalog.All.FirstOrDefault(d => d.Code == stale.Code)?.Severity;
            stderr.WriteLine(severity switch
            {
                DiagnosticSeverity.Info => $"info: warnings baseline entry '{stale.Code} {stale.Subject}' is for an info, which needs no baseline entry; remove it.",
                DiagnosticSeverity.Error => $"info: warnings baseline entry '{stale.Code} {stale.Subject}' is for an error, which no baseline accepts; remove it.",
                _ => $"info: warnings baseline entry '{stale.Code} {stale.Subject}' no longer occurs; remove it or run with --update-warnings-baseline.",
            });
        }

        if (!gate.Failed)
            return true;

        stderr.WriteLine(baseline is null
            ? $"error: {gate.Rejected.Count} warning(s) treated as errors (--warnings-as-errors); nothing was written."
            : $"error: {gate.Rejected.Count} warning(s) not in the warnings baseline {options.WarningsBaseline}; nothing was written.");
        return false;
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
