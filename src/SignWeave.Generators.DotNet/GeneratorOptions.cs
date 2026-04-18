namespace SignWeave.Generators.DotNet;

public sealed record GeneratorOptions
{
    public required string IrVersion { get; init; }
    public required string GeneratorVersion { get; init; }
    public string RootNamespace { get; init; } = "SignWeave.GeneratedClient";
    public bool EmitBanner { get; init; } = true;
}
