namespace SignWeave.Generators.DotNet;

public sealed record GeneratorOptions
{
    public required string IrVersion { get; init; }
    public required string GeneratorVersion { get; init; }
    public string RootNamespace { get; init; } = "SignWeave.GeneratedClient";

    /// <summary>
    /// Prefix for the façade, options and DI-extension names. <c>null</c> falls back to the
    /// sanitized <c>Model.Header.SourceProjectName</c>.
    /// </summary>
    public string? ClientName { get; init; }
    public bool EmitBanner { get; init; } = true;
}
