using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using SignWeave.Core.Diagnostics;

namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// Says whether a project's design-time build runs without an MSBuild error.
/// <paramref name="multiTargeted"/> is set when the project was loaded once per target framework.
/// </summary>
internal delegate Task<bool> DesignTimeBuildCheck(string projectPath, bool multiTargeted, CancellationToken cancellationToken);

/// <summary>
/// Turns MSBuildWorkspace load messages into SW9001/SW9002. Their subject is the file name of the
/// project the message names (e.g. <c>Lib.csproj</c>), never its absolute path, so a warnings
/// baseline entry matches on every machine.
/// </summary>
internal static partial class WorkspaceDiagnostics
{
    private const int MaxParallelBuildChecks = 4;

    /// <summary>
    /// The load problems among what the workspace reported. Two kinds of message say nothing about
    /// the load and are left out:
    /// <list type="bullet">
    ///   <item>a failure for a project whose design-time build has no error: MSBuildWorkspace
    ///   reports every MSBuild log entry as a failure, in the same words for a warning (a NuGet
    ///   audit hit, NU1510, …) and an error (#150);</item>
    ///   <item>the warning about a project reference to a library that produces no reference
    ///   assembly, such as netstandard2.0, which MSBuildWorkspace resolves correctly (#149).</item>
    /// </list>
    /// Both checks are structural, so they don't depend on the language of the messages.
    /// </summary>
    public static async Task<IReadOnlyList<SignWeaveDiagnostic>> CollectAsync(
        IEnumerable<WorkspaceDiagnostic> reported,
        Solution solution,
        DesignTimeBuildCheck designTimeBuildIsClean,
        CancellationToken cancellationToken)
    {
        var failures = new Dictionary<WorkspaceDiagnostic, LoadedProject?>();
        var diagnostics = reported.ToList();
        foreach (var diagnostic in diagnostics.Where(d => d.Kind == WorkspaceDiagnosticKind.Failure))
            failures[diagnostic] = NamedProject(diagnostic, solution);

        // Each named project is built once, however many messages it has.
        var cleanBuilds = new ConcurrentDictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var named = failures.Values.OfType<LoadedProject>().DistinctBy(p => p.Path, StringComparer.OrdinalIgnoreCase);
        await Parallel.ForEachAsync(
            named,
            new ParallelOptions { MaxDegreeOfParallelism = MaxParallelBuildChecks, CancellationToken = cancellationToken },
            async (project, ct) => cleanBuilds[project.Path] = await designTimeBuildIsClean(project.Path, project.MultiTargeted, ct));

        var result = new List<SignWeaveDiagnostic>();
        foreach (var diagnostic in diagnostics)
        {
            if (diagnostic.Kind == WorkspaceDiagnosticKind.Failure)
            {
                // A referenced F# or Visual Basic project: the workspace does not read its language,
                // and its types are unknown to the run, which says so and goes on (#260).
                if (ProjectFileName().Match(diagnostic.Message) is { Success: true } projectFile
                    && !projectFile.Value.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
                {
                    result.Add(new SignWeaveDiagnostic(
                        DiagnosticCatalog.ProjectLanguageNotRead,
                        projectFile.Value,
                        "The backend references a project in a language the generator does not read, so the types of that project are unknown to the run: "
                        + "a reference to one of them is the any-type (SW4002), and the compiler errors that its missing types cause do not stop the run (SW9008). "
                        + "Move the types the client needs into a C# project. The workspace said: " + diagnostic.Message));
                    continue;
                }

                // Without a loaded project to check, a failure stays one.
                if (failures[diagnostic] is { } project && cleanBuilds[project.Path])
                    continue;
                result.Add(From(isFailure: true, diagnostic.Message));
            }
            else if (!IsReferenceWithoutReferenceAssembly(diagnostic, solution))
            {
                result.Add(From(isFailure: false, diagnostic.Message));
            }
        }
        return result;
    }

    public static SignWeaveDiagnostic From(bool isFailure, string message)
    {
        var project = ProjectFileName().Match(message);
        return new SignWeaveDiagnostic(
            isFailure ? DiagnosticCatalog.ProjectLoadFailure : DiagnosticCatalog.ProjectLoadWarning,
            project.Success ? project.Value : "workspace",
            message);
    }

    private sealed record LoadedProject(string Path, bool MultiTargeted);

    /// <summary>The one loaded project whose path the message contains; null when it names none or several.</summary>
    private static LoadedProject? NamedProject(WorkspaceDiagnostic diagnostic, Solution solution)
    {
        var named = ProjectsNamedIn(diagnostic, solution)
            .GroupBy(p => p.FilePath!, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return named is [var only] ? new LoadedProject(only.Key, MultiTargeted: only.Count() > 1) : null;
    }

    private static IEnumerable<Project> ProjectsNamedIn(WorkspaceDiagnostic diagnostic, Solution solution)
        => solution.Projects.Where(p => p.FilePath is { } path && diagnostic.Message.Contains(path, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// "Found project reference without a matching metadata reference" for a referenced project
    /// that has no reference assembly. MSBuildProjectLoader only accepts a match when the
    /// referenced project has one (TargetRefPath), which the SDK defines for .NET 5+ C# projects
    /// only. It then falls back to the first candidate, which is the right one when the project
    /// has a single target. With several targets the pick can be wrong, so that warning stays.
    /// </summary>
    private static bool IsReferenceWithoutReferenceAssembly(WorkspaceDiagnostic diagnostic, Solution solution)
        => diagnostic is ProjectDiagnostic { Kind: WorkspaceDiagnosticKind.Warning } warning
            && ProjectsNamedIn(diagnostic, solution).ToList() is [{ OutputRefFilePath: null } referenced]
            && solution.GetProject(warning.ProjectId)?.ProjectReferences.Any(r => r.ProjectId == referenced.Id) == true;

    [GeneratedRegex(@"[^\\/'""\s]+\.(?:cs|vb|fs)proj\b")]
    private static partial Regex ProjectFileName();
}
