namespace SignWeave.Generators.Vue;

public sealed record GeneratorOptions
{
    public required string IrVersion { get; init; }
    public required string GeneratorVersion { get; init; }
    public bool EmitBanner { get; init; } = true;

    /// <summary>
    /// Whether the REST composables are emitted (target option <c>restWrappers</c>). The hub
    /// composables are emitted either way.
    /// </summary>
    public bool RestWrappers { get; init; } = true;
}
