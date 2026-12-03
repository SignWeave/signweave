namespace SignWeave.Config;

/// <summary>
/// The closed set of target options each adapter understands, keyed by the target's adapter
/// (ADR 0022). Validation runs at config-load time so a typo or an invalid value fails before
/// extraction starts.
/// </summary>
internal static class TargetOptionsSchema
{
    private sealed record OptionRule(string Key, Func<string, bool> IsValid, string Expectation);

    // One key for both adapters that add wrappers: REST composables (vue), REST hooks (react).
    private static readonly OptionRule RestWrappers = new(
        WrapperTargetOptions.RestWrappersKey, WrapperTargetOptions.IsBoolean, "true or false");

    // The TanStack Query building blocks of both adapters (ADR 0041).
    private static readonly OptionRule TanStackQuery = new(
        WrapperTargetOptions.TanStackQueryKey, WrapperTargetOptions.IsBoolean, "true or false");

    private static readonly Dictionary<string, OptionRule[]> RulesByAdapter = new(StringComparer.Ordinal)
    {
        [Adapters.TypeScript] = [],
        [Adapters.Vue] = [RestWrappers, TanStackQuery],
        [Adapters.React] = [RestWrappers, TanStackQuery],
        [Adapters.DotNet] =
        [
            new(DotNetTargetOptions.RootNamespaceKey, CSharpNames.IsValidNamespace,
                "a valid C# namespace: dot-separated identifiers that are not C# keywords, e.g. 'MyApp.Client'"),
            new(DotNetTargetOptions.ClientNameKey, CSharpNames.IsValidIdentifier,
                "a valid C# identifier without dots that is not a C# keyword, e.g. 'MyApp'"),
            // A mapping, checked on its own below (#127).
            new(DotNetTargetOptions.PackageVersionsKey, _ => true, "a mapping of a package id to its version"),
            new(DotNetTargetOptions.CentralPackageManagementKey, WrapperTargetOptions.IsBoolean, "true or false"),
        ],
    };

    public static void Validate(TargetConfig target)
    {
        if (target.Options.Count == 0)
            return;

        // The adapter is validated before the options (ConfigLoader.ValidateAdapter).
        var name = target.Name!;
        var adapter = target.ResolvedAdapter!;
        var rules = RulesByAdapter[adapter];

        foreach (var (key, value) in target.Options)
        {
            var rule = rules.FirstOrDefault(r => r.Key == key);
            if (rule is null)
            {
                throw new ConfigException(rules.Length == 0
                    ? $"Target '{name}' sets option '{key}', but the {adapter} adapter takes no options."
                    : $"Target '{name}' has unknown option '{key}'. "
                      + $"Known options for the {adapter} adapter: {string.Join(", ", rules.Select(r => r.Key))}.");
            }

            if (key == DotNetTargetOptions.PackageVersionsKey && adapter == Adapters.DotNet)
            {
                ValidatePackageVersions(name, value);
                continue;
            }

            if (value is not string text)
                throw new ConfigException($"Option '{key}' on target '{name}' has no single value, but must be {rule.Expectation}.");

            if (!rule.IsValid(text))
                throw new ConfigException($"Option '{key}' on target '{name}' is '{text}', but must be {rule.Expectation}.");
        }

        if (adapter == Adapters.DotNet
            && target.Options.ContainsKey(DotNetTargetOptions.PackageVersionsKey)
            && target.Options.TryGetValue(DotNetTargetOptions.CentralPackageManagementKey, out var central) && central as string == "true")
        {
            throw new ConfigException(
                $"Target '{name}' sets both '{DotNetTargetOptions.PackageVersionsKey}' and '{DotNetTargetOptions.CentralPackageManagementKey}: true'. "
                + "With central package management the versions are the PackageVersion items of the repository's Directory.Packages.props; set them there.");
        }
    }

    /// <summary><c>packageVersions</c>: a mapping of a package the generated project references to a version NuGet takes (#127).</summary>
    private static void ValidatePackageVersions(string target, object? value)
    {
        const string Key = DotNetTargetOptions.PackageVersionsKey;
        var entries = DotNetTargetOptions.Entries(value)
            ?? throw new ConfigException($"Option '{Key}' on target '{target}' must be a mapping of a package id to its version, e.g. 'System.Text.Json: 8.0.5'.");
        foreach (var (package, version) in entries)
        {
            if (DotNetTargetOptions.KnownPackage(package) is null)
            {
                throw new ConfigException(
                    $"Option '{Key}' on target '{target}' names the package '{package}', which the generated project does not reference. "
                    + $"It references: {string.Join(", ", DotNetTargetOptions.Packages)}.");
            }
            if (!DotNetTargetOptions.IsPackageVersion(version))
            {
                throw new ConfigException(
                    $"Option '{Key}' on target '{target}' gives '{package}' the version '{version}', but it must be a NuGet version "
                    + "('8.0.11'), a floating version ('8.0.*') or a range ('[8.0.11]', '[8.0.1, 9.0)').");
            }
        }
    }
}
