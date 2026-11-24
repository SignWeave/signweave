using SignWeave.Config;
using SignWeave.Generators.DotNet.Tests.Fixtures;
using SignWeave.Roslyn.Extraction;
using SignWeave.Tests.Shared;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.EndToEnd;

/// <summary>
/// #224, ADR 0024: a .NET client without a REST operation has no <c>Rest/RestClients.cs</c>, a
/// file with nothing but its namespace, and still builds. The backend has hubs only, or the
/// target excludes every controller.
/// </summary>
public sealed class HubOnlyBackendTests
{
    private static IReadOnlyList<EmittedFile> Generate(string source, string? yaml = null)
    {
        var model = SymbolExtractor.ExtractFromCompilation(SourceCompilation.Build(source), new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Feeds",
            Target = "dotnet",
            Config = yaml is null ? null : ConfigLoader.Parse(yaml),
        }).Model;
        return DotNetGenerator.Generate(model, new GeneratorOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            RootNamespace = "Feeds.Client",
            EmitBanner = false,
        });
    }

    public static TheoryData<string, string?> WithoutRest => new()
    {
        { HubOnlyBackend.WithoutController, null },
        { HubOnlyBackend.WithController, HubOnlyBackend.ExcludingTheController("dotnet") },
    };

    [Theory]
    [MemberData(nameof(WithoutRest))]
    public void Without_A_Rest_Operation_There_Is_No_Rest_File(string source, string? yaml)
    {
        var files = Generate(source, yaml);

        Assert.DoesNotContain(files, f => f.RelativePath.StartsWith("Rest/", StringComparison.Ordinal));
        Assert.Contains(files, f => f.RelativePath == "Hubs/HubClients.cs");
        // Nothing names the namespace that no file declares any more.
        Assert.All(files.Where(f => f.RelativePath.EndsWith(".cs", StringComparison.Ordinal)), f => Assert.DoesNotContain("Feeds.Client.Rest;", f.Contents));
    }

    [Theory]
    [MemberData(nameof(WithoutRest))]
    public void The_Whole_Client_Compiles(string source, string? yaml)
        => GeneratedCodeCompiler.CompileWholeClient(Generate(source, yaml));

    [Fact]
    public void With_The_Controller_The_Rest_File_Is_There()
    {
        var files = Generate(HubOnlyBackend.WithController);

        Assert.Contains(files, f => f.RelativePath == "Rest/RestClients.cs");
        GeneratedCodeCompiler.CompileWholeClient(files);
    }
}
