using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace SignWeave.Generators.TypeScript.Tests.Fixtures;

internal static class SampleBackendCompilation
{
    public static CSharpCompilation Build()
    {
        var folder = LocateSampleBackendFolder();
        var sharedRefs = BuildSharedReferences();

        // SampleBackend references SampleBackend.Models; compile models first and add as reference.
        var modelsRef = BuildModelsReference(sharedRefs);

        var sources = Directory.EnumerateFiles(folder, "*.cs", SearchOption.AllDirectories)
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                     && !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Select(File.ReadAllText)
            .ToList();

        // SDK Web projects rely on auto-generated implicit global usings that live in obj/.
        // We normally skip obj/, so splice them back in when found.
        var globalUsingsFile = Directory
            .EnumerateFiles(folder, "*.GlobalUsings.g.cs", SearchOption.AllDirectories)
            .FirstOrDefault();
        if (globalUsingsFile is not null)
            sources.Add(File.ReadAllText(globalUsingsFile));

        var trees = sources
            .Select(s => CSharpSyntaxTree.ParseText(s, new CSharpParseOptions(LanguageVersion.CSharp12)))
            .ToList();

        return CSharpCompilation.Create(
            "SampleBackend",
            trees,
            [.. sharedRefs, modelsRef],
            new CSharpCompilationOptions(
                OutputKind.ConsoleApplication,
                nullableContextOptions: NullableContextOptions.Enable));
    }

    private static MetadataReference BuildModelsReference(IReadOnlyList<MetadataReference> sharedRefs)
    {
        var modelsFolder = LocateSampleModelsFolder();
        var modelsSources = Directory.EnumerateFiles(modelsFolder, "*.cs", SearchOption.AllDirectories)
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                     && !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Select(File.ReadAllText);
        var modelsTrees = modelsSources
            .Select(s => CSharpSyntaxTree.ParseText(s, new CSharpParseOptions(LanguageVersion.CSharp12)));
        var modelsCompilation = CSharpCompilation.Create(
            "SampleBackend.Models",
            modelsTrees,
            sharedRefs,
            new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: NullableContextOptions.Enable));
        using var stream = new MemoryStream();
        var result = modelsCompilation.Emit(stream);
        if (!result.Success)
            throw new InvalidOperationException(
                "SampleBackend.Models compilation failed:\n"
                + string.Join("\n", result.Diagnostics
                    .Where(d => d.Severity == DiagnosticSeverity.Error)
                    .Select(d => d.ToString())));
        stream.Position = 0;
        return MetadataReference.CreateFromStream(stream);
    }

    internal static IReadOnlyList<MetadataReference> BuildSharedReferences()
    {
        var refs = new List<MetadataReference>();

        var tpa = (string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")
            ?? throw new InvalidOperationException("TRUSTED_PLATFORM_ASSEMBLIES not set; net8.0+ required.");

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

        AddAssemblyOf(refs, typeof(Microsoft.AspNetCore.Mvc.ControllerBase));
        AddAssemblyOf(refs, typeof(Microsoft.AspNetCore.Mvc.ApiControllerAttribute));
        AddAssemblyOf(refs, typeof(Microsoft.AspNetCore.Mvc.HttpGetAttribute));
        AddAssemblyOf(refs, typeof(Microsoft.AspNetCore.Mvc.IActionResult));
        AddAssemblyOf(refs, typeof(Microsoft.AspNetCore.SignalR.Hub));
        AddAssemblyOf(refs, typeof(Microsoft.AspNetCore.Routing.IEndpointRouteBuilder));
        AddAssemblyOf(refs, typeof(Microsoft.AspNetCore.Builder.WebApplication));
        AddAssemblyOf(refs, typeof(Microsoft.AspNetCore.Builder.WebApplicationBuilder));
        AddAssemblyOf(refs, typeof(System.Text.Json.Serialization.JsonPolymorphicAttribute));
        AddAssemblyOf(refs, typeof(System.Text.Json.JsonNamingPolicy));
        AddAssemblyOf(refs, typeof(SignWeave.HubReceiverAttribute));

        return refs
            .Cast<PortableExecutableReference>()
            .GroupBy(r => r.FilePath, StringComparer.OrdinalIgnoreCase)
            .Select(g => (MetadataReference)g.First())
            .ToList();
    }

    private static void AddAssemblyOf(List<MetadataReference> refs, Type type)
    {
        var location = type.Assembly.Location;
        if (!string.IsNullOrEmpty(location))
            refs.Add(MetadataReference.CreateFromFile(location));
    }

    private static string LocateSampleBackendFolder()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "samples", "SampleBackend");
            if (Directory.Exists(candidate)
                && File.Exists(Path.Combine(candidate, "SampleBackend.csproj")))
            {
                return candidate;
            }
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException(
            "Could not locate samples/SampleBackend by walking up from " + AppContext.BaseDirectory);
    }

    private static string LocateSampleModelsFolder()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "samples", "SampleBackend.Models");
            if (Directory.Exists(candidate)
                && File.Exists(Path.Combine(candidate, "SampleBackend.Models.csproj")))
            {
                return candidate;
            }
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException(
            "Could not locate samples/SampleBackend.Models by walking up from " + AppContext.BaseDirectory);
    }
}
