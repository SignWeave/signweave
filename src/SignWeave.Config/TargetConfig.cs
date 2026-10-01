using YamlDotNet.Serialization;

namespace SignWeave.Config;

/// <summary>
/// One consumer of the generated clients: a named surface generated with one adapter (ADR 0022).
/// </summary>
public sealed record TargetConfig
{
    /// <summary>
    /// The consumer id, selected by <c>--target</c> or the MSBuild <c>GeneratorTarget</c> and
    /// matched by <c>Targets</c> strings in <c>[ClientInclude/Exclude/Rename]</c>.
    /// </summary>
    public string? Name { get; init; }

    /// <summary>The generator (<see cref="Adapters"/>). Defaults to <see cref="Name"/>.</summary>
    public string? Adapter { get; init; }

    /// <summary>
    /// Default output directory, relative to the <c>signweave.yaml</c>. <c>--out</c> or the
    /// MSBuild <c>OutputDir</c> wins over it.
    /// </summary>
    public string? Output { get; init; }

    /// <summary>Has no effect (SW5002); removed in 1.0.0-beta.1.</summary>
    public string? Extends { get; init; }

    /// <summary>Type-name glob patterns to include. Empty list = include everything unless excluded.</summary>
    public List<string> Include { get; init; } = [];

    /// <summary>Type-name glob patterns to exclude. Wins over include.</summary>
    public List<string> Exclude { get; init; } = [];

    /// <summary>Free-form per-adapter options bag. Adapters interpret their own keys.</summary>
    public Dictionary<string, object?> Options { get; init; } = [];

    /// <summary>The adapter this consumer is generated with: <see cref="Adapter"/>, else <see cref="Name"/>.</summary>
    [YamlIgnore]
    public string? ResolvedAdapter => Adapter ?? Name;
}
