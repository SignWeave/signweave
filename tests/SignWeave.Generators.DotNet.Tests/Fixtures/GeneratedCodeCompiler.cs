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
    /// <param name="files">The emitted files.</param>
    /// <param name="symbols">
    /// The preprocessor symbols of the target framework the generated project builds for, e.g.
    /// <c>NET5_0_OR_GREATER</c> for its modern targets; none by default.
    /// </param>
    public static Assembly Compile(IEnumerable<EmittedFile> files, IReadOnlyList<string>? symbols = null) => Compile(files, References.Value, symbols);

    /// <summary>
    /// Compiles a whole client, hub clients and façade included, against the live runtime and
    /// the SignalR client assembly the tests use themselves. A generated
    /// <c>HubClient(HubConnection)</c> constructor therefore binds to the very
    /// <see cref="HubConnection"/> type a test constructs.
    /// </summary>
    public static Assembly CompileWholeClient(IEnumerable<EmittedFile> files) => Compile(files, WholeClientReferences.Value);

    /// <summary>
    /// The errors of a whole client, and the warnings that a member hides another (CS0108, CS0114),
    /// one line each; empty when it compiles cleanly.
    /// </summary>
    /// <remarks>
    /// The compilation is checked on the calling thread only (<c>concurrentBuild: false</c>): a
    /// test checks many at once (<c>MethodNameCompileTests</c>), and checked concurrently, each fans
    /// out into the thread pool that the hosted backends and the hub clients of the other tests run
    /// on, whose messages then wait behind it (#328).
    /// </remarks>
    public static IReadOnlyList<string> Problems(IEnumerable<EmittedFile> files)
    {
        var trees = files
            .Where(f => f.RelativePath.EndsWith(".cs", StringComparison.Ordinal))
            .Select(f => CSharpSyntaxTree.ParseText(f.Contents, new CSharpParseOptions(LanguageVersion.CSharp12), f.RelativePath))
            .ToList();
        var compilation = CSharpCompilation.Create(
            "Generated." + Guid.NewGuid().ToString("N"), trees, WholeClientReferences.Value,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable, concurrentBuild: false));
        var problems = compilation.GetDiagnostics()
            .Where(d => d.Severity == DiagnosticSeverity.Error || d.Id is "CS0108" or "CS0114")
            .Select(d => d.ToString())
            .ToList();
        // A generated type has no overloads: a second member of a name is one that took another's
        // (a lambda would bind to either). Except EnsureSuccess() on tasks, one per result (#297).
        foreach (var type in Types(compilation.Assembly.GlobalNamespace).Where(t => !t.IsRecord && t.Name != "ApiResultExtensions"))
        {
            foreach (var group in type.GetMembers().Where(m => !m.IsImplicitlyDeclared && m is IMethodSymbol { MethodKind: MethodKind.Ordinary } or IPropertySymbol)
                .GroupBy(m => m.Name, StringComparer.Ordinal).Where(g => g.Count() > 1))
            {
                problems.Add($"{type.Name}.{group.Key} is declared {group.Count()} times");
            }
        }
        return problems;

        static IEnumerable<INamedTypeSymbol> Types(INamespaceSymbol ns)
            => ns.GetTypeMembers().SelectMany(t => t.GetTypeMembers().Prepend(t)).Concat(ns.GetNamespaceMembers().SelectMany(Types));
    }

    /// <summary>The symbol the generated code asks for, which the SDK defines for the runtime the tests compile against.</summary>
    private static readonly string[] LiveRuntime = ["NET6_0_OR_GREATER"];

    private static Assembly Compile(IEnumerable<EmittedFile> files, IReadOnlyList<MetadataReference> references, IReadOnlyList<string>? symbols = null)
    {
        var trees = files
            .Where(f => f.RelativePath.EndsWith(".cs", StringComparison.Ordinal))
            .Select(f => CSharpSyntaxTree.ParseText(
                f.Contents, new CSharpParseOptions(LanguageVersion.CSharp12, preprocessorSymbols: symbols ?? LiveRuntime), f.RelativePath))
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
