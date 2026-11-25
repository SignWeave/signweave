using System.Collections.ObjectModel;
using System.Text.RegularExpressions;

namespace SignWeave.Config;

/// <summary>
/// Typed view of the <c>dotnet</c> adapter's target options. Values are validated when the
/// config is loaded; <c>null</c> means "not set, use the default".
/// </summary>
public sealed record DotNetTargetOptions
{
    internal const string RootNamespaceKey = "rootNamespace";
    internal const string ClientNameKey = "clientName";
    internal const string PackageVersionsKey = "packageVersions";
    internal const string CentralPackageManagementKey = "centralPackageManagement";

    /// <summary>
    /// The packages the generated project references, by the id NuGet knows them by (#127). The
    /// versions of exactly these can be set with <c>packageVersions</c>.
    /// </summary>
    public static IReadOnlyList<string> Packages { get; } =
    [
        "Microsoft.AspNetCore.SignalR.Client",
        "Microsoft.Extensions.Options",
        "Microsoft.Extensions.DependencyInjection.Abstractions",
        "System.Text.Json",
        "Microsoft.Bcl.AsyncInterfaces",
    ];

    private static readonly IReadOnlyDictionary<string, string> NoVersions = new ReadOnlyDictionary<string, string>(new Dictionary<string, string>());

    /// <summary>Root namespace of the generated client (default <c>{SourceProject}.Client</c>).</summary>
    public string? RootNamespace { get; init; }

    /// <summary>
    /// Prefix for the façade, options and DI names (<c>{ClientName}Client</c>,
    /// <c>Add{ClientName}Client</c>, …). Default: the sanitized source project name.
    /// </summary>
    public string? ClientName { get; init; }

    /// <summary>
    /// The version of a package of <see cref="Packages"/> in the generated project, in place of
    /// the generator's, by the package's id as <see cref="Packages"/> writes it (#127). Empty:
    /// the generator's versions.
    /// </summary>
    public IReadOnlyDictionary<string, string> PackageVersions { get; init; } = NoVersions;

    /// <summary>
    /// Whether the generated project takes its package versions from the central package
    /// management of the repository it is in (<c>Directory.Packages.props</c>) instead of naming
    /// them itself (#127).
    /// </summary>
    public bool CentralPackageManagement { get; init; }

    public static DotNetTargetOptions From(TargetConfig? target) => new()
    {
        RootNamespace = Read(target, RootNamespaceKey),
        ClientName = Read(target, ClientNameKey),
        PackageVersions = ReadVersions(target),
        CentralPackageManagement = Read(target, CentralPackageManagementKey) == "true",
    };

    private static string? Read(TargetConfig? target, string key)
        => target is not null && target.Options.TryGetValue(key, out var value) ? value as string : null;

    private static IReadOnlyDictionary<string, string> ReadVersions(TargetConfig? target)
    {
        if (target is null || !target.Options.TryGetValue(PackageVersionsKey, out var value) || Entries(value) is not { Count: > 0 } entries)
            return NoVersions;
        return new ReadOnlyDictionary<string, string>(entries.ToDictionary(e => KnownPackage(e.Key)!, e => e.Value, StringComparer.Ordinal));
    }

    /// <summary>The entries of a YAML mapping of text, or null for another value.</summary>
    internal static IReadOnlyList<KeyValuePair<string, string>>? Entries(object? value)
    {
        if (value is not IDictionary<object, object> map)
            return null;
        var entries = new List<KeyValuePair<string, string>>();
        foreach (var (key, item) in map)
        {
            if (key is not string name || item is not string text)
                return null;
            entries.Add(new(name, text));
        }
        return entries;
    }

    /// <summary>A package of <see cref="Packages"/> by its id, in any case as NuGet takes it; null for another.</summary>
    internal static string? KnownPackage(string id) => Packages.FirstOrDefault(p => string.Equals(p, id, StringComparison.OrdinalIgnoreCase));

    private const string Version = @"\d+(\.\d+){0,3}(-[0-9A-Za-z.\-]+)?(\+[0-9A-Za-z.\-]+)?";

    private static readonly Regex VersionPattern = new(
        $@"^({Version}|(\d+\.){{1,3}}\*|[\[\(]\s*({Version})?\s*(,\s*({Version})?\s*)?[\]\)])$",
        RegexOptions.CultureInvariant);

    /// <summary>
    /// Whether the text is what NuGet takes as a <c>Version</c>: a version (<c>8.0.11</c>,
    /// <c>9.0.0-preview.1</c>), a floating one (<c>8.0.*</c>) or a range (<c>[8.0.11]</c>,
    /// <c>[8.0.1, 9.0)</c>). It is written into an XML attribute, so nothing else is.
    /// </summary>
    internal static bool IsPackageVersion(string text) => VersionPattern.IsMatch(text);
}
