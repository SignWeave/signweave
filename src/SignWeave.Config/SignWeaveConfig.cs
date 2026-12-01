using SignWeave.Core.Diagnostics;
using YamlDotNet.Serialization;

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

    /// <summary>
    /// What the backend answers app-wide, outside its actions (ADR 0032). A key in here
    /// replaces what SignWeave detects in the backend's source for that setting.
    /// </summary>
    public ResponsesConfig? Responses { get; init; }

    /// <summary>
    /// Which actions are queries and which are mutations where their HTTP method says otherwise
    /// (ADR 0039). It applies to every target.
    /// </summary>
    public OperationsConfig? Operations { get; init; }

    /// <summary>
    /// Warnings about the file itself — unknown (SW5001) or ineffective (SW5002) keys — reported
    /// together with the extraction's diagnostics (ADR 0021, ADR 0022).
    /// </summary>
    [YamlIgnore]
    public IReadOnlyList<SignWeaveDiagnostic> Diagnostics { get; init; } = [];

    /// <summary>Returns the target whose <c>name</c> matches exactly, or <c>null</c>.</summary>
    public TargetConfig? FindTarget(string name)
        => Targets.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.Ordinal));
}
