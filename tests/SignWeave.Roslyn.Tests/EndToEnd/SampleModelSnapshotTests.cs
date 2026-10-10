using SignWeave.Tests.Shared;

namespace SignWeave.Roslyn.Tests.EndToEnd;

/// <summary>
/// The model extracted from each sample backend, as a snapshot (#72). A change to the
/// extraction shows up here on its own, before it shows up in every generator's output.
/// </summary>
public sealed class SampleModelSnapshotTests
{
    [Theory]
    [InlineData("SampleBackend")]
    [InlineData("SampleAuthBackend")]
    public Task The_Extracted_Model_Matches_Its_Snapshot(string backend)
        => Snapshots.MatchModelAsync(backend, Sample.Named(backend).Extract("typescript"));
}
