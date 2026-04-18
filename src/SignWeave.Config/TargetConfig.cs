namespace SignWeave.Config;

/// <summary>
/// Per-target configuration.
/// </summary>
public sealed record TargetConfig
{
    public string? Name { get; init; }

    /// <summary>Adapter assembly name or short identifier.</summary>
    public string? Adapter { get; init; }

    /// <summary>Output directory, relative to the <c>signweave.yaml</c>.</summary>
    public string? Output { get; init; }

    /// <summary>Name of another target this one extends (e.g. vue extends typescript).</summary>
    public string? Extends { get; init; }

    /// <summary>Type-name glob patterns to include. Empty list = include everything unless excluded.</summary>
    public List<string> Include { get; init; } = [];

    /// <summary>Type-name glob patterns to exclude. Wins over include.</summary>
    public List<string> Exclude { get; init; } = [];

    /// <summary>Free-form per-adapter options bag. Adapters interpret their own keys.</summary>
    public Dictionary<string, object?> Options { get; init; } = [];
}
