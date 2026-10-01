namespace SignWeave.Config;

/// <summary>
/// The generators a config target can use (ADR 0022). A target's <c>adapter</c> names one of
/// them; a <c>Targets</c> string that names one matches every consumer of that adapter.
/// </summary>
public static class Adapters
{
    public const string TypeScript = "typescript";
    public const string Vue = "vue";
    public const string React = "react";
    public const string DotNet = "dotnet";

    public static IReadOnlyList<string> All { get; } = [TypeScript, Vue, React, DotNet];

    public static bool IsKnown(string? id) => id is not null && All.Contains(id, StringComparer.Ordinal);
}
