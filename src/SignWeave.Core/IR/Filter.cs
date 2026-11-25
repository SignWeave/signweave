namespace SignWeave.Core.IR;

/// <summary>
/// Per-target include/exclude decisions for a single IR node.
/// Populated by the filter resolver during IR construction.
/// </summary>
public sealed record FilterMetadata
{
    public required IReadOnlyDictionary<string, FilterDecision> PerTarget { get; init; }

    public static FilterMetadata Empty { get; } = new()
    {
        PerTarget = new Dictionary<string, FilterDecision>(),
    };
}

/// <summary>
/// The decision for one target on one IR node, with a human-readable reason
/// so <c>signweave inspect --explain</c> can show why something is in or out.
/// </summary>
public sealed record FilterDecision
{
    public required bool IsIncluded { get; init; }

    /// <summary>
    /// Why this decision was made.
    /// Examples: <c>"Attribute:ClientExclude"</c>, <c>"Config:Exclude"</c>, <c>"Default"</c>.
    /// An include list gives <c>"Config:Include"</c> to a type a glob covers and
    /// <c>"Config:IncludeByName"</c> to one an entry names by its full name; only the second
    /// is an explicit include, like <c>"Attribute:ClientInclude"</c>.
    /// </summary>
    public required string Reason { get; init; }

    public IReadOnlyList<string> Tags { get; init; } = [];

    /// <summary>
    /// Target-language identifier override from <c>[ClientRename]</c>, or from the target's
    /// <c>renames</c> in <c>signweave.yaml</c> (#85). Null when the symbol keeps its source name.
    /// </summary>
    public string? RenamedTo { get; init; }
}
