using SignWeave.Tests.Shared;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.EndToEnd;

/// <summary>
/// Checks on the whole output of the <c>dotnet</c> target for each sample backend.
/// </summary>
public sealed class SampleOutputTests
{
    /// <summary>The files as the CLI generates them for the target, banner included.</summary>
    internal static IReadOnlyList<EmittedFile> Generate(Sample sample)
        => DotNetGenerator.Generate(sample.Extract("dotnet"), new GeneratorOptions
        {
            IrVersion = Sample.IrVersion,
            GeneratorVersion = Sample.GeneratorVersion,
            RootNamespace = $"{sample.Name}.Client",
        });

    [Theory]
    [InlineData("SampleBackend")]
    [InlineData("SampleAuthBackend")]
    public void Every_File_Has_Lf_Line_Endings(string backend)
    {
        // Same input, same bytes on every OS (#161): no file may carry the platform's line ending.
        Assert.All(Generate(Sample.Named(backend)), file => Assert.DoesNotContain("\r", file.Contents, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("SampleBackend")]
    [InlineData("SampleAuthBackend")]
    public Task The_Output_Matches_Its_Snapshots(string backend)
        => Snapshots.MatchFilesAsync(backend, Generate(Sample.Named(backend)).Select(file => (file.RelativePath, file.Contents)));
}
