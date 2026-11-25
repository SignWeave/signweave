using SignWeave.Config;
using SignWeave.Generators.TypeScript.Tests.Fixtures;
using SignWeave.Roslyn.Extraction;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.EndToEnd;

/// <summary>
/// #224, ADR 0024: a target without a REST operation has no <c>rest-client.ts</c> and none of the
/// runtime files only that file needs. The backend has hubs only, or the target excludes every
/// controller.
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
            Target = "typescript",
            Config = yaml is null ? null : ConfigLoader.Parse(yaml),
        }).Model;
        return TypeScriptGenerator.Generate(model, new GeneratorOptions { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", EmitBanner = false });
    }

    public static TheoryData<string, string?> WithoutRest => new()
    {
        { HubOnlyBackend.WithoutController, null },
        { HubOnlyBackend.WithController, HubOnlyBackend.ExcludingTheController("typescript") },
    };

    [Theory]
    [MemberData(nameof(WithoutRest))]
    public void Without_A_Rest_Operation_Only_The_Schema_The_Hub_Client_And_The_Entry_Point_Are_Generated(string source, string? yaml)
    {
        var files = Generate(source, yaml);

        Assert.Equal(["client.ts", "hub-client.ts", "schema.ts"], files.Select(f => f.RelativePath).Order(StringComparer.Ordinal));
        Assert.All(files, f => Assert.DoesNotContain("rest-client", f.Contents));
        Assert.All(files, f => Assert.DoesNotContain("runtime/", f.Contents));
    }

    [TypeScriptTheory]
    [MemberData(nameof(WithoutRest))]
    public void The_Output_Type_Checks(string source, string? yaml)
        => TypeScriptCheck.AssertTypeChecks(Generate(source, yaml).Select(file => (file.RelativePath, file.Contents)));

    [Fact]
    public void With_The_Controller_The_Rest_Files_Are_There()
    {
        var files = Generate(HubOnlyBackend.WithController);

        Assert.Equal(
            ["client.ts", "hub-client.ts", "rest-client.ts", "runtime/http-adapter.ts", "runtime/http-client.ts", "schema.ts"],
            files.Select(f => f.RelativePath).Order(StringComparer.Ordinal));
    }
}
