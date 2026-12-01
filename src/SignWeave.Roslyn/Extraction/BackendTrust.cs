using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using SignWeave.Core.Diagnostics;

namespace SignWeave.Roslyn.Extraction;

/// <summary>What the load of the backend says before anything is extracted (#260).</summary>
/// <param name="Errors">What keeps the backend from being read; the run fails with them.</param>
/// <param name="Warnings">What the run reports and goes on with (SW9008, SW9009, SW9010).</param>
/// <param name="RestoreHint">The sentence that says to restore, or null when every project is restored.</param>
/// <param name="UnreadAssemblies">The assemblies of referenced projects in a language the run does not read (SW9009).</param>
internal sealed record TrustResult(
    IReadOnlyList<SignWeaveDiagnostic> Errors,
    IReadOnlyList<SignWeaveDiagnostic> Warnings,
    string? RestoreHint,
    IReadOnlySet<string> UnreadAssemblies);

/// <summary>
/// Whether the loaded backend can be trusted to give the client it would serve (#260). A backend
/// that was not restored, whose sources are gone or that does not compile still loads, and its
/// extraction then silently loses what does not resolve: a base type of another project, a
/// package's type, every controller. Such a run fails with SW9003 or SW9005 instead; what the model
/// reads is checked once it is extracted (SW9004, <see cref="ModelTypeScan"/>).
/// <para>
/// A healthy backend is never rejected for what the run itself cannot load. Where a source
/// generator could not be loaded (built for a newer compiler than the run's, or a generator project
/// of the solution that was not built yet) or a referenced project is in a language the workspace
/// does not read, a compiler error of the projects concerned cannot be told apart from what the
/// missing code would have provided. None of them fails the run then: they are one warning
/// (SW9008), unless a project is not restored, which needs no list of errors to be known.
/// </para>
/// </summary>
internal static class BackendTrust
{
    /// <summary>How many compiler errors a message lists.</summary>
    internal const int Shown = 5;

    /// <param name="projectPath">The project as the caller named it, for the commands of the hints.</param>
    /// <param name="entry">The backend project.</param>
    /// <param name="compilation">The backend's compilation.</param>
    /// <param name="unreadByWorkspace">Referenced project files the workspace refused for their language (SW9009).</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    public static async Task<TrustResult> CheckAsync(
        string projectPath, Project entry, Compilation compilation, IReadOnlyList<string> unreadByWorkspace, CancellationToken cancellationToken)
    {
        var errors = new List<SignWeaveDiagnostic>();
        var warnings = new List<SignWeaveDiagnostic>();

        // A referenced F# or Visual Basic project is in the solution without a compilation: its
        // types are unknown to the run, which says so and goes on.
        var unread = Closure(entry).Where(p => p.Id != entry.Id && p.Language != LanguageNames.CSharp).ToList();
        foreach (var project in unread)
        {
            warnings.Add(new SignWeaveDiagnostic(
                DiagnosticCatalog.ProjectLanguageNotRead,
                FileName(project),
                $"The backend references a project in {project.Language}, a language the generator does not read, so the types of that project are unknown to the run: "
                + "a reference to one of them is the any-type (SW4002), and the compiler errors in the projects that reference it do not stop the run (SW9008). "
                + "Move the types the client needs into a C# project."));
        }
        var unreadAssemblies = unreadByWorkspace.Select(Path.GetFileNameWithoutExtension).OfType<string>()
            .Concat(unread.Select(p => p.AssemblyName))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var closure = Closure(entry).Where(p => p.Language == LanguageNames.CSharp).ToList();
        var notRestored = closure.Where(p => !HasAssetsFile(p)).Select(FileName).ToList();
        var restoreHint = notRestored.Count > 0
            ? $"The backend is not restored ({string.Join(", ", notRestored)} without project.assets.json): run `dotnet restore \"{projectPath}\"` (or a build) before generating."
            : null;

        // A project without a source of its own: the backend, as a damaged or partial checkout
        // leaves it, is an error; a referenced project can have content only (shared settings),
        // which cannot be told apart, and is a warning.
        var withoutSources = new HashSet<ProjectId>();
        foreach (var project in closure)
        {
            if (await DeclaresAnythingAsync(project, cancellationToken))
                continue;
            withoutSources.Add(project.Id);
            if (project.Id == entry.Id)
            {
                errors.Add(new SignWeaveDiagnostic(
                    DiagnosticCatalog.NoSourceFiles,
                    FileName(project),
                    "The backend project has no source file that declares a type or has top-level statements, so there is nothing to read and the client would be empty. "
                    + "Its folder may be incomplete, as a damaged or partial checkout leaves it, or the project's Compile items match no file. Check out the sources again."));
            }
            else
            {
                warnings.Add(new SignWeaveDiagnostic(
                    DiagnosticCatalog.ReferencedProjectWithoutSources,
                    FileName(project),
                    "A project the backend references has no C# source file that declares a type. If that is unexpected (a damaged or partial checkout), "
                    + "its controllers, hubs and types are missing from the client; check the sources out again."));
            }
        }

        // What the run could not load, per project: asked only of a project with compiler errors,
        // so a healthy backend does not touch its analyzer references.
        var causesOf = new Dictionary<ProjectId, List<string>>();
        List<string> CausesOf(Project project)
        {
            if (!causesOf.TryGetValue(project.Id, out var causes))
            {
                var below = Closure(project);
                causes = below.Where(p => p.Language == LanguageNames.CSharp).SelectMany(UnloadedGenerators)
                    .Concat(below.Where(p => p.Id != project.Id && p.Language != LanguageNames.CSharp).Select(p => $"the {p.Language} project {FileName(p)}"))
                    // A project the workspace refused has no place in the graph: it may be below any project.
                    .Concat(unreadByWorkspace.Select(p => $"the project {p}"))
                    .Distinct(StringComparer.Ordinal)
                    .ToList();
                causesOf[project.Id] = causes;
            }
            return causes;
        }

        var tolerated = new List<(Project Project, Diagnostic Error)>();
        var toleratedCauses = new List<string>();
        foreach (var project in closure)
        {
            // Without a source of its own, an executable has no entry point either; that says nothing more.
            if (withoutSources.Contains(project.Id))
                continue;
            var projectCompilation = project.Id == entry.Id ? compilation : await project.GetCompilationAsync(cancellationToken);
            if (projectCompilation is null)
                continue;

            // An error of the compiler's own, not a warning the project makes one
            // (TreatWarningsAsErrors, WarningsAsErrors, an .editorconfig severity): that one is
            // no reason the backend could not be read.
            var compilerErrors = projectCompilation.GetDiagnostics(cancellationToken)
                .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error && d.DefaultSeverity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
                .OrderBy(d => d.Location.SourceTree?.FilePath, StringComparer.Ordinal)
                .ThenBy(d => d.Location.SourceSpan.Start)
                .ToList();
            if (compilerErrors.Count == 0)
                continue;

            // While code is missing that the project would have, none of its errors can be told from
            // that code's absence; only a missing restore still decides.
            if (restoreHint is null && CausesOf(project) is { Count: > 0 } causes)
            {
                tolerated.AddRange(compilerErrors.Select(e => (project, e)));
                toleratedCauses.AddRange(causes);
                continue;
            }

            errors.Add(new SignWeaveDiagnostic(
                DiagnosticCatalog.CompilerErrors,
                FileName(project),
                $"{compilerErrors.Count} compiler error(s): {List(compilerErrors.Select(d => Describe(d, project)))}. "
                + "What the extraction reads of code that does not compile can be incomplete without a sign, so no client is generated. "
                + (restoreHint ?? $"The run compiles the Debug configuration, as `dotnet build \"{projectPath}\"` does by default, which lists every error; fix them (a backend that compiles in Release only fails here).")));
        }

        if (tolerated.Count > 0)
        {
            warnings.Add(new SignWeaveDiagnostic(
                DiagnosticCatalog.CompilerErrorsOfUnloadedCode,
                FileName(entry),
                $"The run could not load {string.Join("; ", toleratedCauses.Distinct(StringComparer.Ordinal))}. "
                + "While it cannot, a real compiler error cannot be told apart from what the missing code would have provided, "
                + $"so none of these {tolerated.Count} compiler error(s) stops the run: {List(tolerated.Select(t => Describe(t.Error, t.Project)))}. "
                + "`dotnet build` of the backend is the judge: if it has errors, fix them. A reference to a type only that code provides is the any-type in the client (SW4002)."));
        }

        return new TrustResult(errors, warnings, restoreHint, unreadAssemblies);
    }

    private static string List(IEnumerable<string> items)
    {
        var all = items.ToList();
        var listed = string.Join("; ", all.Take(Shown));
        return all.Count > Shown ? $"{listed}; and {all.Count - Shown} more" : listed;
    }

    /// <summary>
    /// The generator and analyzer assemblies of the project that the run cannot load, each with the
    /// reason, read from the files without loading them: an assembly that does not exist (a
    /// generator project of the solution that was not built), or one that references a newer
    /// compiler than the run's.
    /// </summary>
    private static IEnumerable<string> UnloadedGenerators(Project project)
    {
        var running = typeof(Compilation).Assembly.GetName().Version!;
        foreach (var reference in project.AnalyzerReferences)
        {
            if (reference.FullPath is not { Length: > 0 } path)
                continue;
            var name = Path.GetFileName(path);
            if (reference is UnresolvedAnalyzerReference || !File.Exists(path))
            {
                yield return $"the source generator {name}, whose assembly does not exist yet (a generator project of the solution that was not built: "
                    + "build the solution once, or at least the generator project)";
            }
            else if (reference is AnalyzerFileReference && ReferencedCompilerVersion(path) is { } referenced && referenced > running)
            {
                yield return $"the source generator {name}, which needs a newer compiler than SignWeave has (it references Microsoft.CodeAnalysis {referenced}, SignWeave has {running})";
            }
        }
    }

    /// <summary>The version of Microsoft.CodeAnalysis an analyzer assembly references; null without one or when it cannot be read.</summary>
    private static Version? ReferencedCompilerVersion(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            using var pe = new System.Reflection.PortableExecutable.PEReader(stream);
            if (!pe.HasMetadata)
                return null;
            var metadata = System.Reflection.Metadata.PEReaderExtensions.GetMetadataReader(pe);
            return metadata.AssemblyReferences
                .Select(metadata.GetAssemblyReference)
                .Where(r => metadata.GetString(r.Name) == "Microsoft.CodeAnalysis")
                .Select(r => r.Version)
                .FirstOrDefault();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or BadImageFormatException)
        {
            return null;
        }
    }

    /// <summary>The project and the projects it references, transitively; each once, in a stable order.</summary>
    internal static List<Project> Closure(Project entry)
    {
        var result = new List<Project> { entry };
        var seen = new HashSet<ProjectId> { entry.Id };
        for (var i = 0; i < result.Count; i++)
        {
            var referenced = result[i].ProjectReferences
                .Select(r => entry.Solution.GetProject(r.ProjectId))
                .OfType<Project>()
                .Where(p => seen.Add(p.Id))
                .OrderBy(p => p.FilePath, StringComparer.Ordinal)
                .ThenBy(p => p.Name, StringComparer.Ordinal);
            result.AddRange(referenced);
        }
        return result;
    }

    /// <summary>
    /// Whether the project's restore result is where a restore writes it: <c>obj/project.assets.json</c>,
    /// or <c>artifacts/obj/&lt;project&gt;/project.assets.json</c> in a folder above it (the
    /// artifacts layout). A <c>BaseIntermediateOutputPath</c> of another name is not found.
    /// </summary>
    private static bool HasAssetsFile(Project project)
    {
        if (project.FilePath is not { } path)
            return true;
        var folder = Path.GetDirectoryName(path)!;
        if (File.Exists(Path.Combine(folder, "obj", "project.assets.json")))
            return true;
        var name = Path.GetFileNameWithoutExtension(path);
        for (var dir = new DirectoryInfo(folder); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "artifacts", "obj", name, "project.assets.json")))
                return true;
        }
        return false;
    }

    private static async Task<bool> DeclaresAnythingAsync(Project project, CancellationToken cancellationToken)
    {
        foreach (var document in project.Documents)
        {
            var root = await document.GetSyntaxRootAsync(cancellationToken);
            if (root is not CompilationUnitSyntax unit)
                continue;
            // A type, a delegate or a top-level statement, also inside a namespace. The files the SDK
            // generates (global usings, assembly attributes) have none.
            if (unit.DescendantNodes(n => n is CompilationUnitSyntax or BaseNamespaceDeclarationSyntax)
                    .Any(n => n is BaseTypeDeclarationSyntax or DelegateDeclarationSyntax or GlobalStatementSyntax))
                return true;
        }
        return false;
    }

    internal static string FileName(Project project)
        => project.FilePath is { } path ? Path.GetFileName(path) : project.Name;

    /// <summary>
    /// <c>File.cs(line,column): CS1234: message</c>, the file relative to the project's folder, the
    /// message in English whatever the machine's language, so a log reads the same everywhere.
    /// </summary>
    private static string Describe(Diagnostic diagnostic, Project project)
    {
        // The list separates the messages; their own full stop would double the message's.
        var message = diagnostic.GetMessage(CultureInfo.InvariantCulture).TrimEnd('.');
        if (!diagnostic.Location.IsInSource)
            return $"{diagnostic.Id}: {message}";
        var span = diagnostic.Location.GetLineSpan();
        var file = span.Path;
        if (project.FilePath is { } projectFile && Path.GetDirectoryName(projectFile) is { } folder && Path.IsPathFullyQualified(file))
            file = Path.GetRelativePath(folder, file);
        return $"{file}({span.StartLinePosition.Line + 1},{span.StartLinePosition.Character + 1}): {diagnostic.Id}: {message}";
    }
}
