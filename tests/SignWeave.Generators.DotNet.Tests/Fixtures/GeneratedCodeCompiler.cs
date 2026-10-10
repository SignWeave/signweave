using System.Reflection;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace SignWeave.Generators.DotNet.Tests.Fixtures;

/// <summary>
/// Compiles emitted C# files in-process and loads the result, so tests can exercise the
/// generated types at runtime (e.g. round-trip them through System.Text.Json).
/// </summary>
internal static class GeneratedCodeCompiler
{
    /// <summary>Compiles files that need the base class library only: contracts and REST clients.</summary>
    public static Assembly Compile(IEnumerable<EmittedFile> files) => Compile(files, References.Value);

    /// <summary>
    /// Compiles a whole client, hub clients and façade included, against the live runtime and
    /// the SignalR client assembly the tests use themselves. A generated
    /// <c>HubClient(HubConnection)</c> constructor therefore binds to the very
    /// <see cref="HubConnection"/> type a test constructs.
    /// </summary>
    public static Assembly CompileWholeClient(IEnumerable<EmittedFile> files) => Compile(files, WholeClientReferences.Value);

    private static Assembly Compile(IEnumerable<EmittedFile> files, IReadOnlyList<MetadataReference> references)
    {
        var trees = files
            .Where(f => f.RelativePath.EndsWith(".cs", StringComparison.Ordinal))
            .Select(f => CSharpSyntaxTree.ParseText(
                f.Contents, new CSharpParseOptions(LanguageVersion.CSharp12), f.RelativePath))
            .ToList();

        var compilation = CSharpCompilation.Create(
            "Generated." + Guid.NewGuid().ToString("N"),
            trees,
            references,
            new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: NullableContextOptions.Enable));

        using var peStream = new MemoryStream();
        var result = compilation.Emit(peStream);
        if (!result.Success)
        {
            throw new InvalidOperationException(
                "Generated code failed to compile in-process:\n"
                + string.Join("\n", result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
        }

        return Assembly.Load(peStream.ToArray());
    }

    private static readonly Lazy<IReadOnlyList<MetadataReference>> References = new(() =>
        TrustedPlatformAssemblies()
            .Where(path => Path.GetFileName(path) is var name
                && (name.StartsWith("System.", StringComparison.Ordinal)
                    || name is "mscorlib.dll" or "netstandard.dll"))
            .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path))
            .ToList());

    private static readonly Lazy<IReadOnlyList<MetadataReference>> WholeClientReferences = new(() =>
        TrustedPlatformAssemblies()
            .Where(path => Path.GetFileName(path) is var name
                && (name.StartsWith("System.", StringComparison.Ordinal)
                    || name.StartsWith("Microsoft.AspNetCore.", StringComparison.Ordinal)
                    || name == "Microsoft.Net.Http.Headers.dll" // EntityTagHeaderValue, an optional TypedResults.File parameter
                    || name.StartsWith("Microsoft.Extensions.", StringComparison.Ordinal)
                    || name is "mscorlib.dll" or "netstandard.dll" or "Microsoft.CSharp.dll"))
            .Append(typeof(HubConnection).Assembly.Location)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path))
            .ToList());

    private static string[] TrustedPlatformAssemblies()
    {
        var tpa = (string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")
            ?? throw new InvalidOperationException("TRUSTED_PLATFORM_ASSEMBLIES not set; net8.0+ required.");
        return tpa.Split(Path.PathSeparator);
    }
}
