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

    /// <summary>
    /// Versions of the packages the generated project references, by package id, in place of the
    /// generator's (the <c>packageVersions</c> target option, #127).
    /// </summary>
    public IReadOnlyDictionary<string, string> PackageVersions { get; init; } = new Dictionary<string, string>();

    /// <summary>
    /// Whether the generated project takes its package versions from the consuming repository's
    /// <c>Directory.Packages.props</c> (the <c>centralPackageManagement</c> target option, #127).
    /// </summary>
    public bool CentralPackageManagement { get; init; }
}
