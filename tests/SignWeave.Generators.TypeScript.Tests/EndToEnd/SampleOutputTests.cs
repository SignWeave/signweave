using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.EndToEnd;

/// <summary>
/// Checks on the whole output of the <c>typescript</c> target for each sample backend.
/// </summary>
public sealed class SampleOutputTests
{
    /// <summary>The files as the CLI generates them for the target, banner included.</summary>
    internal static IReadOnlyList<EmittedFile> Generate(Sample sample)
        => TypeScriptGenerator.Generate(sample.Extract("typescript"), new GeneratorOptions
        {
            IrVersion = Sample.IrVersion,
            GeneratorVersion = Sample.GeneratorVersion,
        });

    [Theory]
    [InlineData("SampleBackend")]
    [InlineData("SampleAuthBackend")]
    public void Every_File_Has_Lf_Line_Endings(string backend)
    {
        // Same input, same bytes on every OS (#161): no file may carry the platform's line ending.
        Assert.All(Generate(Sample.Named(backend)), file => Assert.DoesNotContain("\r", file.Contents, StringComparison.Ordinal));
    }

    [TypeScriptTheory]
    [InlineData("SampleBackend")]
    [InlineData("SampleAuthBackend")]
    public void The_Output_Type_Checks(string backend)
        => TypeScriptCheck.AssertTypeChecks(Generate(Sample.Named(backend)).Select(file => (file.RelativePath, file.Contents)));

    [TypeScriptFact]
    public void A_Consumer_Of_The_Adapter_Contract_The_Options_And_FileResponse_Type_Checks()
        => TypeScriptCheck.AssertTypeChecks(
            [.. Generate(Sample.Backend).Select(file => (file.RelativePath, file.Contents)), ("consumer.ts", AdapterContractCheck.Consumer)]);

    [Theory]
    [InlineData("SampleBackend")]
    [InlineData("SampleAuthBackend")]
    public Task The_Output_Matches_Its_Snapshots(string backend)
        => Snapshots.MatchFilesAsync(backend, Generate(Sample.Named(backend)).Select(file => (file.RelativePath, file.Contents)));
}
