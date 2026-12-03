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

    /// <summary>
    /// Whether <c>queries.ts</c> with the TanStack Query building blocks is emitted and exported
    /// from <c>client.ts</c> (target option <c>tanstackQuery</c>, ADR 0041). Off by default.
    /// </summary>
    public bool TanStackQuery { get; init; }
}
