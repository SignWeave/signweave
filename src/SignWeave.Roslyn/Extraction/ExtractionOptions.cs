namespace SignWeave.Roslyn.Extraction;

public sealed record ExtractionOptions
{
    public required string IrVersion { get; init; }
    public required string GeneratorVersion { get; init; }
    public required string SourceProjectName { get; init; }
    public string Target { get; init; } = "default";
}
