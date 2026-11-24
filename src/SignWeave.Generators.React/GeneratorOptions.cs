namespace SignWeave.Generators.React;

public sealed record GeneratorOptions
{
    public required string IrVersion { get; init; }
    public required string GeneratorVersion { get; init; }
    public bool EmitBanner { get; init; } = true;

    /// <summary>
    /// Whether the REST hooks are emitted (target option <c>restWrappers</c>). The hub
    /// hooks are emitted either way.
    /// </summary>
    public bool RestWrappers { get; init; } = true;
}
