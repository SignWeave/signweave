using SignWeave.Tests.Shared;
using Xunit;
using TsFile = SignWeave.Generators.TypeScript.EmittedFile;

namespace SignWeave.Generators.React.Tests.EndToEnd;

/// <summary>
/// Checks on the whole output of the <c>react</c> target for each sample backend.
/// </summary>
public sealed class SampleOutputTests
{
    /// <summary>The files as the CLI generates them for the target, banner included.</summary>
    internal static IReadOnlyList<TsFile> Generate(Sample sample)
        => ReactGenerator.Generate(sample.Extract("react"), new GeneratorOptions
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
}
