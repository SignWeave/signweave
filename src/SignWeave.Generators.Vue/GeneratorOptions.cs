namespace SignWeave.Generators.Vue;

public sealed record GeneratorOptions
{
    public required string IrVersion { get; init; }
    public required string GeneratorVersion { get; init; }
    public bool EmitBanner { get; init; } = true;
}
