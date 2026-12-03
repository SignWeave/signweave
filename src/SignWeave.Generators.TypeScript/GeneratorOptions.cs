namespace SignWeave.Generators.TypeScript;

public sealed record GeneratorOptions
{
    public required string IrVersion { get; init; }
    public required string GeneratorVersion { get; init; }
    public string Target { get; init; } = "typescript";
    public bool EmitBanner { get; init; } = true;

    /// <summary>
    /// Whether <c>client.ts</c> re-exports <c>queries.ts</c>, which the <c>vue</c> and <c>react</c>
    /// adapters write with <c>tanstackQuery: true</c> (ADR 0041). Only where the model has REST
    /// controllers, as only then is there a <c>queries.ts</c>.
    /// </summary>
    public bool ExportsQueries { get; init; }
}
