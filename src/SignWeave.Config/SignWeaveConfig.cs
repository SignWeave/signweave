namespace SignWeave.Config;

/// <summary>
/// Root schema of a <c>signweave.yaml</c> config file.
/// </summary>
public sealed record SignWeaveConfig
{
    public string? SourceProject { get; init; }

    public SerializationOverride? Serialization { get; init; }

    public List<TargetConfig> Targets { get; init; } = [];

    /// <summary>
    /// ASP.NET route-level options (token resolution, URL casing).
    /// Mirrors the runtime <c>RouteOptions</c> so generated paths are correct
    /// without running the server.
    /// </summary>
    public RouteOptions? RouteOptions { get; init; }

    /// <summary>Returns the target whose <c>name</c> matches exactly, or <c>null</c>.</summary>
    public TargetConfig? FindTarget(string name)
        => Targets.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.Ordinal));
}
