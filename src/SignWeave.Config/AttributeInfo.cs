namespace SignWeave.Config;

/// <summary>
/// Target-agnostic facts extracted from <c>[ClientInclude]</c>,
/// <c>[ClientExclude]</c>, and <c>[ClientRename]</c> attributes on a single
/// source symbol. Produced by <c>SignWeave.Roslyn.Analysis.AttributeReader</c>,
/// consumed by <see cref="FilterResolver"/>.
/// </summary>
public sealed record AttributeInfo
{
    public bool HasInclude { get; init; }
    public IReadOnlyList<string> IncludeTargets { get; init; } = [];

    public bool HasExclude { get; init; }
    public IReadOnlyList<string> ExcludeTargets { get; init; } = [];

    public IReadOnlyList<RenameSpec> Renames { get; init; } = [];
}

public sealed record RenameSpec(string NewName, IReadOnlyList<string> Targets);
