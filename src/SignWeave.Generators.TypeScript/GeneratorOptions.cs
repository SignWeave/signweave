namespace SignWeave.Generators.TypeScript;

public sealed record GeneratorOptions
{
    public required string IrVersion { get; init; }
    public required string GeneratorVersion { get; init; }
    public string Target { get; init; } = "typescript";
    public bool EmitBanner { get; init; } = true;
}
