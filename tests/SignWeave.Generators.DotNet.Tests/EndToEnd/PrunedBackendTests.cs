using System.Text.RegularExpressions;
using SignWeave.Generators.DotNet.Tests.Fixtures;
using SignWeave.Roslyn.Extraction;
using SignWeave.Tests.Shared;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.EndToEnd;

/// <summary>
/// #176: the .NET client of a backend that leaves parts out. The types only an excluded
/// controller, an excluded action, an excluded or streaming hub method or a header parameter that is left out
/// uses are not generated, and the client compiles without them.
/// </summary>
public sealed class PrunedBackendTests
{
    private static readonly Lazy<(IReadOnlyList<EmittedFile> Files, ExtractionResult Extraction)> Generated = new(Generate);

    private static (IReadOnlyList<EmittedFile>, ExtractionResult) Generate()
    {
        var extraction = SymbolExtractor.ExtractFromCompilation(SourceCompilation.Build(PrunedBackend.Source), new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Pruned",
            Target = "dotnet",
        });
        var files = DotNetGenerator.Generate(extraction.Model, new GeneratorOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            RootNamespace = "Pruned.Client",
            EmitBanner = false,
        });
        return (files, extraction);
    }

    [Fact]
    public void The_Whole_Client_Compiles()
        => GeneratedCodeCompiler.CompileWholeClient(Generated.Value.Files);

    [Fact]
    public void No_File_Names_A_Type_Of_The_Left_Out_Parts()
    {
        Assert.DoesNotContain(Generated.Value.Extraction.Diagnostics, d => d.Code == "SW4002");
        foreach (var file in Generated.Value.Files)
        {
            foreach (var pruned in PrunedBackend.PrunedTypes)
                Assert.False(Regex.IsMatch(file.Contents, $@"\b{pruned}\b"), $"{file.RelativePath} names {pruned}");
        }
    }

    [Fact]
    public void The_Contracts_Have_The_Types_The_Client_References_And_The_Included_One()
    {
        var contracts = Generated.Value.Files.Single(f => f.RelativePath == "Contracts.cs").Contents;

        foreach (var kept in PrunedBackend.KeptTypes)
            Assert.Matches($@"(record|enum|class) {kept}\b", contracts);
    }
}
