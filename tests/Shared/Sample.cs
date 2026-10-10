using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;

namespace SignWeave.Tests.Shared;

/// <summary>
/// A sample backend as an in-memory compilation, for the tests that look at a backend's
/// whole generated output. Linked into each generator test project.
/// </summary>
/// <remarks>
/// The sources of a referenced sample project are compiled in. Extraction from a compilation
/// has no solution to find a project reference in, and the types of a metadata reference are
/// not generated; with the sources inline the output has the types the CLI generates.
/// </remarks>
internal sealed class Sample
{
    /// <summary><c>samples/SampleBackend</c> with <c>samples/SampleBackend.Models</c>.</summary>
    public static readonly Sample Backend = new("SampleBackend", "SampleBackend", "SampleBackend.Models");

    /// <summary>
    /// <c>samples/SampleAuthBackend</c>. Its compilation has errors: the JWT packages are not
    /// referenced here. They concern <c>Program.cs</c> and the token issuer, which the
    /// extractor does not read for types.
    /// </summary>
    public static readonly Sample AuthBackend = new("SampleAuthBackend", "SampleAuthBackend");

    public const string IrVersion = "0.1.0";
    public const string GeneratorVersion = "0.1.0-test";

    public static Sample Named(string name) => name switch
    {
        "SampleBackend" => Backend,
        "SampleAuthBackend" => AuthBackend,
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, "Not a sample backend."),
    };

    private readonly Lazy<CSharpCompilation> _compilation;

    private Sample(string name, params string[] folders)
    {
        Name = name;
        _compilation = new Lazy<CSharpCompilation>(() => Compile(name, folders));
    }

    /// <summary>The project name, which is also the name the generators derive theirs from.</summary>
    public string Name { get; }

    public CSharpCompilation Compilation => _compilation.Value;

    /// <summary>The backend's model as the given target sees it.</summary>
    public Model Extract(string target)
        => SymbolExtractor.ExtractFromCompilation(Compilation, new ExtractionOptions
        {
            IrVersion = IrVersion,
            GeneratorVersion = GeneratorVersion,
            SourceProjectName = Name,
            Target = target,
        }).Model;

    private static CSharpCompilation Compile(string name, string[] folders)
    {
        var samples = LocateSamplesFolder();
        var separator = Path.DirectorySeparatorChar;

        // obj/ is left out except for the implicit global usings an SDK web project gets there:
        // one file per project, whichever configuration was built.
        var trees = folders
            .SelectMany(folder => Directory.EnumerateFiles(Path.Combine(samples, folder), "*.cs", SearchOption.AllDirectories))
            .Where(path => !path.Contains($"{separator}bin{separator}", StringComparison.Ordinal))
            .Where(path => !path.Contains($"{separator}obj{separator}", StringComparison.Ordinal)
                        || path.EndsWith(".GlobalUsings.g.cs", StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.Ordinal)
            .DistinctBy(path => path.EndsWith(".GlobalUsings.g.cs", StringComparison.OrdinalIgnoreCase) ? Path.GetFileName(path) : path)
            .Select(path => CSharpSyntaxTree.ParseText(File.ReadAllText(path), new CSharpParseOptions(LanguageVersion.CSharp12), path))
            .ToList();

        return CSharpCompilation.Create(
            name,
            trees,
            References.Value,
            new CSharpCompilationOptions(OutputKind.ConsoleApplication, nullableContextOptions: NullableContextOptions.Enable));
    }

    private static readonly Lazy<IReadOnlyList<MetadataReference>> References = new(() =>
    {
        var platform = (string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")
            ?? throw new InvalidOperationException("TRUSTED_PLATFORM_ASSEMBLIES is not set.");

        // The shared frameworks of the test host (it references Microsoft.AspNetCore.App), plus
        // SignWeave.Attributes, which the sample backends reference.
        return platform.Split(Path.PathSeparator)
            .Where(path =>
            {
                var file = Path.GetFileName(path);
                return file.StartsWith("System.", StringComparison.Ordinal)
                    || file.StartsWith("Microsoft.AspNetCore.", StringComparison.Ordinal)
                    || file.StartsWith("Microsoft.Extensions.", StringComparison.Ordinal)
                    || file is "Microsoft.Net.Http.Headers.dll" or "mscorlib.dll" or "netstandard.dll" or "Microsoft.CSharp.dll";
            })
            .Append(typeof(SignWeave.HubReceiverAttribute).Assembly.Location)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path))
            .ToList();
    });

    private static string LocateSamplesFolder()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "samples");
            if (File.Exists(Path.Combine(candidate, "SampleBackend", "SampleBackend.csproj")))
                return candidate;
        }
        throw new DirectoryNotFoundException("Could not locate the samples folder from " + AppContext.BaseDirectory);
    }
}
