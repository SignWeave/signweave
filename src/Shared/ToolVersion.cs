using System.Reflection;

namespace SignWeave.Output;

/// <summary>
/// The version of the tool (e.g. <c>1.0.0-beta.2</c>), in the one form every place names it:
/// <c>signweave --version</c>, the banner of the generated files and <c>generatorVersion</c> in the
/// manifest (#407, #408, ADR 0024). Shared by the CLI and the MSBuild task; each names the version
/// of its own assembly.
/// </summary>
internal static class ToolVersion
{
    /// <summary>
    /// The package version. The AssemblyVersion is pinned to 1.0.0.0 and would hide the
    /// pre-release; build metadata (<c>+sha</c>) is stripped so the output stays deterministic.
    /// </summary>
    public static string Current { get; } =
        typeof(ToolVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
        ?? typeof(ToolVersion).Assembly.GetName().Version?.ToString(3)
        ?? "0.0.0";
}
