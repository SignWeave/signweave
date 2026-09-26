using SignWeave.Config;

namespace SignWeave.Build;

/// <summary>
/// Resolves the .NET client's root namespace and client name. The <c>SignWeaveBackend</c> item
/// metadata lives in the consuming project and wins over the target options in the shared
/// <c>signweave.yaml</c>; whatever is still <c>null</c> falls back to the router's defaults.
/// </summary>
internal static class DotNetNames
{
    public static (string? RootNamespace, string? ClientName) Resolve(
        string? metadataRootNamespace, string? metadataClientName, DotNetTargetOptions yaml)
        => (NullIfBlank(metadataRootNamespace) ?? yaml.RootNamespace,
            NullIfBlank(metadataClientName) ?? yaml.ClientName);

    private static string? NullIfBlank(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value;
}
