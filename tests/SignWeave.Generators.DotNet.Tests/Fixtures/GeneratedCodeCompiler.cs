using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace SignWeave.Generators.DotNet.Tests.Fixtures;

/// <summary>
/// Compiles emitted C# files in-process and loads the result, so tests can exercise the
/// generated types at runtime (e.g. round-trip them through System.Text.Json).
/// </summary>
internal static class GeneratedCodeCompiler
{
    public static Assembly Compile(IEnumerable<EmittedFile> files)
    {
        var trees = files
            .Where(f => f.RelativePath.EndsWith(".cs", StringComparison.Ordinal))
            .Select(f => CSharpSyntaxTree.ParseText(
                f.Contents, new CSharpParseOptions(LanguageVersion.CSharp12), f.RelativePath))
            .ToList();

        var compilation = CSharpCompilation.Create(
            "Generated." + Guid.NewGuid().ToString("N"),
            trees,
            References.Value,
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
    {
        var tpa = (string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")
            ?? throw new InvalidOperationException("TRUSTED_PLATFORM_ASSEMBLIES not set; net8.0+ required.");

        return tpa.Split(Path.PathSeparator)
            .Where(path => Path.GetFileName(path) is var name
                && (name.StartsWith("System.", StringComparison.Ordinal)
                    || name is "mscorlib.dll" or "netstandard.dll"))
            .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path))
            .ToList();
    });
}
