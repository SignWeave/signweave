namespace SignWeave.Config;

/// <summary>
/// The closed set of target options each adapter understands, keyed by the target's adapter
/// (ADR 0022). Validation runs at config-load time so a typo or an invalid value fails before
/// extraction starts.
/// </summary>
internal static class TargetOptionsSchema
{
    private sealed record OptionRule(string Key, Func<string, bool> IsValid, string Expectation);

    private static readonly Dictionary<string, OptionRule[]> RulesByAdapter = new(StringComparer.Ordinal)
    {
        [Adapters.TypeScript] = [],
        [Adapters.Vue] = [],
        [Adapters.React] = [],
        [Adapters.DotNet] =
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

            if (value is not string text)
                throw new ConfigException($"Option '{key}' on target '{name}' must be a string.");

            if (!rule.IsValid(text))
                throw new ConfigException($"Option '{key}' on target '{name}' is '{text}', but must be {rule.Expectation}.");
        }
    }
}
