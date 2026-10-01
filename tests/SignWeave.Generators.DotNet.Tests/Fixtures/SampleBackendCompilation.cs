using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace SignWeave.Generators.DotNet.Tests.Fixtures;

internal static class SampleBackendCompilation
{
    public static CSharpCompilation Build()
    {
        var folder = LocateSampleBackendFolder();
        var modelsFolder = LocateSampleModelsFolder();

        // Include SampleBackend.Models sources inline so ExtractFromCompilation
        // (which has no MSBuildWorkspace solution context) can walk CrossProjectPing
        // via compilation.Assembly.  The CLI end-to-end test exercises true
        // cross-project extraction via ExtractFromProjectAsync + MSBuildWorkspace.
        var files = Directory.EnumerateFiles(folder, "*.cs", SearchOption.AllDirectories)
            .Concat(Directory.EnumerateFiles(modelsFolder, "*.cs", SearchOption.AllDirectories))
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                     || p.EndsWith(".GlobalUsings.g.cs", StringComparison.OrdinalIgnoreCase))
            .ToList();

        var trees = files
            .Select(p => CSharpSyntaxTree.ParseText(File.ReadAllText(p), new CSharpParseOptions(LanguageVersion.CSharp12), p))
            .ToList();

        return CSharpCompilation.Create(
            "SampleBackend",
            trees,
            BuildSharedReferences(),
            new CSharpCompilationOptions(
                OutputKind.ConsoleApplication,
                nullableContextOptions: NullableContextOptions.Enable));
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
