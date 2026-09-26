namespace SignWeave.Config;

/// <summary>
/// The closed set of target options each adapter understands. Adapters are identified by the
/// target <c>name</c>, because that is what the CLI and the MSBuild task route on. Validation
/// runs at config-load time so a typo or an invalid value fails before extraction starts.
/// </summary>
internal static class TargetOptionsSchema
{
    private sealed record OptionRule(string Key, Func<string, bool> IsValid, string Expectation);

    private static readonly Dictionary<string, OptionRule[]> RulesByAdapter = new(StringComparer.Ordinal)
    {
        ["typescript"] = [],
        ["vue"] = [],
        ["react"] = [],
        ["dotnet"] =
        [
            new(DotNetTargetOptions.RootNamespaceKey, CSharpNames.IsValidNamespace,
                "a valid C# namespace: dot-separated identifiers that are not C# keywords, e.g. 'MyApp.Client'"),
            new(DotNetTargetOptions.ClientNameKey, CSharpNames.IsValidIdentifier,
                "a valid C# identifier without dots that is not a C# keyword, e.g. 'MyApp'"),
        ],
    };

    public static void Validate(TargetConfig target)
    {
        if (target.Options.Count == 0)
            return;

        var name = target.Name!;
        if (!RulesByAdapter.TryGetValue(name, out var rules))
        {
            throw new ConfigException(
                $"Target '{name}' sets options, but '{name}' is not a known adapter "
                + $"({string.Join(", ", RulesByAdapter.Keys)}). Options are validated per adapter.");
        }

        foreach (var (key, value) in target.Options)
        {
            var rule = rules.FirstOrDefault(r => r.Key == key);
            if (rule is null)
            {
                throw new ConfigException(rules.Length == 0
                    ? $"Target '{name}' sets option '{key}', but the {name} adapter takes no options."
                    : $"Target '{name}' has unknown option '{key}'. "
                      + $"Known options for the {name} adapter: {string.Join(", ", rules.Select(r => r.Key))}.");
            }

            if (value is not string text)
                throw new ConfigException($"Option '{key}' on target '{name}' must be a string.");

            if (!rule.IsValid(text))
                throw new ConfigException($"Option '{key}' on target '{name}' is '{text}', but must be {rule.Expectation}.");
        }
    }
}
