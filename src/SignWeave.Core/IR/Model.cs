namespace SignWeave.Core.IR;

/// <summary>
/// The top-level SignWeave IR (intermediate representation).
/// Produced by an input extractor, consumed by output generators.
/// </summary>
public sealed record Model
{
    public required ModelHeader Header { get; init; }

    public required IReadOnlyList<TypeDefinition> Types { get; init; }

    public required IReadOnlyList<HubContract> Hubs { get; init; }

    public required IReadOnlyList<RestResource> Rest { get; init; }

    public required SerializationContext Serialization { get; init; }
}

/// <summary>
/// Metadata about the IR extraction run itself. Deterministic fields only are
/// referenced in generated output — <see cref="ExtractedAt"/> and
/// <see cref="SourceCommitSha"/> are for telemetry/logs.
/// </summary>
public sealed record ModelHeader
{
    /// <summary>Semver of the IR schema used by this model.</summary>
    public required string IrVersion { get; init; }

    /// <summary>Version of the SignWeave tool that produced this model.</summary>
    public required string GeneratorVersion { get; init; }

    /// <summary>Name of the source project the IR was extracted from.</summary>
    public required string SourceProjectName { get; init; }

    public DateTimeOffset ExtractedAt { get; init; }

    public string? SourceCommitSha { get; init; }
}

/// <summary>
/// Stable identifier for a type in the IR. Remains byte-identical across
/// runs with identical inputs, so diffs are meaningful.
/// </summary>
public readonly record struct TypeId(string Value)
{
    public override string ToString() => Value;
}

/// <summary>
/// Deprecation info carried from <c>[System.Obsolete]</c> on the source symbol.
/// Present on operations, hub methods, and DTO types so generators can surface
/// the deprecation at every consumer call site (C# <c>[Obsolete]</c>,
/// TS <c>@deprecated</c> JSDoc).
/// </summary>
public sealed record Obsolescence
{
    /// <summary>Deprecation message, if one was given.</summary>
    public string? Message { get; init; }

    /// <summary>True when <c>[Obsolete(..., error: true)]</c> — use should be a compile error.</summary>
    public bool IsError { get; init; }
}

/// <summary>
/// Source-code origin of an IR node (for diagnostics and "go to source"
/// in generated artifacts). Null for types imported from external assemblies.
/// </summary>
public sealed record SourceLocation
{
    public required string FilePath { get; init; }

    public int StartLine { get; init; }

    public int StartColumn { get; init; }
}
