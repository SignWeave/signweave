using SignWeave.Core.IR;

namespace SignWeave.Generators.TypeScript;

/// <summary>
/// The sentences the TypeScript family's hub clients say about a hub's authorization (#46,
/// ADR 0018 addendum), also in the Vue composable and the React hook.
/// </summary>
internal static class HubAuthorizationDocs
{
    /// <summary>What connecting requires, followed by <paramref name="how"/>; null where it requires nothing.</summary>
    public static string? Connect(HubContract hub, string how)
        => hub.Authorization is { } required ? $"Connecting requires {required.Describe()}. {how}" : null;

    /// <summary>What invoking the method requires beyond what connecting does; null where it is nothing more.</summary>
    public static string? Invoke(HubContract hub, HubMethod method, string how)
        => method.Authorization is { } required && !required.SameAs(hub.Authorization) ? $"Requires {required.Describe()}: {how}" : null;

    /// <summary>A summary and a sentence behind it, either of which may be missing.</summary>
    public static string? Join(string? summary, string? more)
        => string.IsNullOrWhiteSpace(summary) ? more : more is null ? summary : summary.TrimEnd() + " " + more;
}
