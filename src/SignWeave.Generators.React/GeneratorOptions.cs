namespace SignWeave.Generators.React;

public sealed record GeneratorOptions
{
    public required string IrVersion { get; init; }
    public required string GeneratorVersion { get; init; }
    public bool EmitBanner { get; init; } = true;
}
