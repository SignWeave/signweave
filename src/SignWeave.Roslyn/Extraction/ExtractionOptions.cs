using SignWeave.Config;

namespace SignWeave.Roslyn.Extraction;

public sealed record ExtractionOptions
{
    public required string IrVersion { get; init; }
    public required string GeneratorVersion { get; init; }
    public required string SourceProjectName { get; init; }
    public string Target { get; init; } = "default";

    /// <summary>
    /// Optional parsed <c>signweave.yaml</c>. When non-null, the resolver
    /// applies per-target include/exclude rules on top of source-level attributes.
    /// </summary>
    public SignWeaveConfig? Config { get; init; }
}
