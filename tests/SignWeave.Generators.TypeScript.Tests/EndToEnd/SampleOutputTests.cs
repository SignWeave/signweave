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

    [ESLintTheory]
    [InlineData("SampleBackend")]
    [InlineData("SampleAuthBackend")]
    public void The_Output_Passes_ESLint_Strict(string backend)
        => TypeScriptCheck.AssertPassesESLint(Generate(Sample.Named(backend)).Select(file => (file.RelativePath, file.Contents)));

    [ESLintFact]
    public void The_ESLint_Exception_Covers_Only_The_Empty_Interface()
    {
        // #336: the check allows empty interfaces (no-empty-object-type, allowInterfaces: "always").
        // The unmodified preset reports nothing else but the entry point's two overloads (#360),
        // the documented exception for overloads, so the exception hides nothing else.
        var files = Generate(Sample.Backend);
        var findings = TypeScriptCheck.ESLintFindings(files.Select(file => (file.RelativePath, file.Contents)));
        Assert.Equal(
            [("client.ts", "@typescript-eslint/unified-signatures"), ("schema.ts", "@typescript-eslint/no-empty-object-type")],
            findings.Select(f => (f.File, f.Rule!)).Order());
        var finding = findings.Single(f => f.File == "schema.ts");

        Assert.Equal(("schema.ts", "@typescript-eslint/no-empty-object-type"), (finding.File, finding.Rule));
        var lines = files.Single(file => file.RelativePath == "schema.ts").Contents.Split('\n');
        Assert.Equal(["export interface CashPayment {", "}"], lines[(finding.Line - 1)..(finding.Line + 1)]);
    }

    [TypeScriptFact]
    public void A_Consumer_Of_The_Adapter_Contract_The_Options_And_FileResponse_Type_Checks()
        => TypeScriptCheck.AssertTypeChecks(
            [.. Generate(Sample.Backend).Select(file => (file.RelativePath, file.Contents)), ("consumer.ts", AdapterContractCheck.Consumer)]);

    [TypeScriptFact]
    public void Reading_A_Clone_Of_A_Response_Leaves_Its_Body_To_The_Client()
    {
        // #263: what an adapter returns has clone(), and a wrapper that reads the clone hands on
        // a response the generated client can still read.
        var output = TypeScriptCheck.Run(
            [.. Generate(Sample.Backend).Select(file => (file.RelativePath, file.Contents)), ("consumer.ts", AdapterContractCheck.Consumer), ("clone-check.ts", AdapterContractCheck.CloneCheck)],
            "clone-check.ts");

        Assert.Equal(
            ["fetch: kept body", "hand-written: kept /body", """wrapper: {"note":"pong"} / {"note":"pong"}""", "clone after reading: TypeError"],
            output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }

    [Theory]
    [InlineData("SampleBackend")]
    [InlineData("SampleAuthBackend")]
    public Task The_Output_Matches_Its_Snapshots(string backend)
        => Snapshots.MatchFilesAsync(backend, Generate(Sample.Named(backend)).Select(file => (file.RelativePath, file.Contents)));
}
