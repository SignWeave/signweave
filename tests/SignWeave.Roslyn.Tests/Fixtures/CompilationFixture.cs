using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace SignWeave.Roslyn.Tests.Fixtures;

internal static class CompilationFixture
{
    private static readonly IReadOnlyList<MetadataReference> SharedReferences = BuildSharedReferences();

    public static CSharpCompilation Build(string source, string assemblyName = "TestAssembly")
    {
        var tree = CSharpSyntaxTree.ParseText(
            source,
            new CSharpParseOptions(LanguageVersion.CSharp12));

        return CSharpCompilation.Create(
            assemblyName,
            [tree],
            SharedReferences,
            new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: NullableContextOptions.Enable));
    }

    public static CSharpCompilation Build(IEnumerable<string> sources, string assemblyName = "TestAssembly")
    {
        var trees = sources.Select(s => CSharpSyntaxTree.ParseText(
            s,
            new CSharpParseOptions(LanguageVersion.CSharp12)));

        return CSharpCompilation.Create(
            assemblyName,
            trees,
            SharedReferences,
            new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: NullableContextOptions.Enable));
    }

    private static IReadOnlyList<MetadataReference> BuildSharedReferences()
    {
        var refs = new List<MetadataReference>();

        // BCL via the trusted-platform-assemblies fan-out (works on net8.0+):
        var tpa = (string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")
            ?? throw new InvalidOperationException("TRUSTED_PLATFORM_ASSEMBLIES not set; CompilationFixture requires net8.0+ runtime.");

        foreach (var path in tpa.Split(Path.PathSeparator))
        {
            var name = Path.GetFileName(path);
            if (name.StartsWith("System.", StringComparison.Ordinal)
                || name.StartsWith("Microsoft.AspNetCore.", StringComparison.Ordinal)
                || name == "Microsoft.Net.Http.Headers.dll" // EntityTagHeaderValue, an optional TypedResults.File parameter
                || name.StartsWith("Microsoft.Extensions.", StringComparison.Ordinal)
                || name is "mscorlib.dll" or "netstandard.dll" or "Microsoft.CSharp.dll")
            {
                refs.Add(MetadataReference.CreateFromFile(path));
            }
        }

        // ASP.NET Core 8 reference assemblies — load by reflecting on a known type from each assembly.
        AddAssemblyOf(refs, typeof(Microsoft.AspNetCore.Mvc.ControllerBase));            // Microsoft.AspNetCore.Mvc.Core
        AddAssemblyOf(refs, typeof(Microsoft.AspNetCore.Mvc.ApiControllerAttribute));    // Microsoft.AspNetCore.Mvc.Core
        AddAssemblyOf(refs, typeof(Microsoft.AspNetCore.Mvc.HttpGetAttribute));          // Microsoft.AspNetCore.Mvc.Core
        AddAssemblyOf(refs, typeof(Microsoft.AspNetCore.Mvc.IActionResult));             // Microsoft.AspNetCore.Mvc.Abstractions
        AddAssemblyOf(refs, typeof(Microsoft.AspNetCore.SignalR.Hub));                   // Microsoft.AspNetCore.SignalR.Core
        AddAssemblyOf(refs, typeof(Microsoft.AspNetCore.Routing.IEndpointRouteBuilder)); // Microsoft.AspNetCore.Routing
        AddAssemblyOf(refs, typeof(Microsoft.AspNetCore.Builder.WebApplication));        // Microsoft.AspNetCore
        AddAssemblyOf(refs, typeof(Microsoft.AspNetCore.Builder.WebApplicationBuilder)); // same
        AddAssemblyOf(refs, typeof(Microsoft.AspNetCore.Http.HttpResults.Ok));           // Microsoft.AspNetCore.Http.Results

        // System.Text.Json (for [JsonPolymorphic], [JsonDerivedType], JsonStringEnumConverter)
        AddAssemblyOf(refs, typeof(System.Text.Json.Serialization.JsonPolymorphicAttribute));
        AddAssemblyOf(refs, typeof(System.Text.Json.JsonNamingPolicy));

        // SignWeave.Attributes
        AddAssemblyOf(refs, typeof(SignWeave.HubReceiverAttribute));

        // De-duplicate by file path so we don't add the same assembly twice.
        return refs
            .Cast<PortableExecutableReference>()
            .GroupBy(r => r.FilePath, StringComparer.OrdinalIgnoreCase)
            .Select(g => (MetadataReference)g.First())
            .ToList();
    }

    /// <summary>
    /// Builds <paramref name="source"/> with <paramref name="librarySource"/> as a referenced
    /// project: a compilation reference, which is what a project reference is when a backend is
    /// loaded from its project. The library's methods then have source, in syntax trees that
    /// belong to another compilation than the entry's.
    /// </summary>
    public static CSharpCompilation BuildWithProjectReference(string librarySource, string source, string libraryAssemblyName = "TestLibrary")
    {
        var library = Build(librarySource, libraryAssemblyName);
        var errors = library.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        if (errors.Count > 0)
            throw new InvalidOperationException("The library does not compile:\n" + string.Join("\n", errors));

        return CSharpCompilation.Create(
            "TestAssembly",
            [CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.CSharp12))],
            [.. SharedReferences, library.ToMetadataReference()],
            new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: NullableContextOptions.Enable));
    }

    public static (CSharpCompilation Models, CSharpCompilation Entry) BuildWithReference(
        string modelsSource,
        string entrySource,
        string modelsAssemblyName = "TestModels",
        string entryAssemblyName = "TestEntry")
    {
        var models = Build(modelsSource, modelsAssemblyName);

        using var stream = new System.IO.MemoryStream();
        var emitResult = models.Emit(stream);
        if (!emitResult.Success)
            throw new InvalidOperationException(
                "Models compilation failed to emit:\n"
                + string.Join("\n", emitResult.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
        stream.Position = 0;
        var modelsRef = MetadataReference.CreateFromStream(stream);

        var entryTree = CSharpSyntaxTree.ParseText(
            entrySource,
            new CSharpParseOptions(LanguageVersion.CSharp12));

        var entry = CSharpCompilation.Create(
            entryAssemblyName,
            [entryTree],
            [.. SharedReferences, modelsRef],
            new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: NullableContextOptions.Enable));

        return (models, entry);
    }

    public static CSharpCompilation BuildFromFolder(string folderPath, string assemblyName)
        => BuildFromFolderCore(folderPath, assemblyName, []);

    /// <summary>
    /// Builds <paramref name="mainFolder"/> as the entry compilation, first compiling
    /// <paramref name="dependencyFolder"/> as a referenced DLL (emitted in memory).
    /// This mirrors the MSBuildWorkspace ProjectReference relationship for in-memory tests.
    /// </summary>
    public static CSharpCompilation BuildFromFolderWithDependency(
        string mainFolder,
        string mainAssemblyName,
        string dependencyFolder,
        string dependencyAssemblyName)
    {
        // Compile the dependency project as a library.
        var depCompilation = BuildFromFolderCore(
            dependencyFolder,
            dependencyAssemblyName,
            [],
            outputKind: OutputKind.DynamicallyLinkedLibrary);

        using var stream = new System.IO.MemoryStream();
        var emitResult = depCompilation.Emit(stream);
        if (!emitResult.Success)
            throw new InvalidOperationException(
                $"Dependency compilation '{dependencyAssemblyName}' failed to emit:\n"
                + string.Join("\n", emitResult.Diagnostics
                    .Where(d => d.Severity == DiagnosticSeverity.Error)
                    .Select(d => d.ToString())));

        stream.Position = 0;
        var depRef = MetadataReference.CreateFromStream(stream);

        return BuildFromFolderCore(mainFolder, mainAssemblyName, [depRef]);
    }

    private static CSharpCompilation BuildFromFolderCore(
        string folderPath,
        string assemblyName,
        IReadOnlyList<MetadataReference> extraRefs,
        OutputKind outputKind = OutputKind.ConsoleApplication)
    {
        if (!Directory.Exists(folderPath))
            throw new DirectoryNotFoundException($"Source folder not found: {folderPath}");

        // Collect hand-written source files, skipping bin/ and obj/ build artifacts.
        var sources = Directory.EnumerateFiles(folderPath, "*.cs", SearchOption.AllDirectories)
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                     && !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Select(File.ReadAllText)
            .ToList();

        // SDK Web projects rely on auto-generated implicit global usings (e.g. System, System.Collections.Generic,
        // Microsoft.AspNetCore.*). The generated file lives in obj/ which we normally skip, so we splice it back
        // in when it exists — without it the compilation would fail on every BCL type.
        var globalUsingsFile = Directory
            .EnumerateFiles(folderPath, "*.GlobalUsings.g.cs", SearchOption.AllDirectories)
            .FirstOrDefault();
        if (globalUsingsFile is not null)
            sources.Add(File.ReadAllText(globalUsingsFile));

        var trees = sources.Select(s => CSharpSyntaxTree.ParseText(
            s,
            new CSharpParseOptions(LanguageVersion.CSharp12)));

        // Use ConsoleApplication so top-level statement programs (Program.cs) compile cleanly.
        // The extractor only reads type declarations and doesn't care about output kind.
        return CSharpCompilation.Create(
            assemblyName,
            trees,
            [.. SharedReferences, .. extraRefs],
            new CSharpCompilationOptions(
                outputKind,
                nullableContextOptions: NullableContextOptions.Enable));
    }

    private static void AddAssemblyOf(List<MetadataReference> refs, Type type)
    {
        var location = type.Assembly.Location;
        if (!string.IsNullOrEmpty(location))
            refs.Add(MetadataReference.CreateFromFile(location));
    }
}
