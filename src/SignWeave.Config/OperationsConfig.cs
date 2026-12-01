using SignWeave.Core.Diagnostics;
using YamlDotNet.RepresentationModel;

namespace SignWeave.Config;

/// <summary>
/// <c>operations</c> in <c>signweave.yaml</c> (ADR 0039): which actions are queries and which are
/// mutations where their HTTP method says otherwise. Each entry is a pattern of the full name of
/// the controller, a <c>.</c> and the action's C# method name, with the globs of <c>include</c>
/// and <c>exclude</c> (<see cref="GlobMatcher"/>). It applies to every target; a
/// <c>[ClientQuery]</c> or <c>[ClientMutation]</c> on the action wins over it.
/// </summary>
public sealed record OperationsConfig
{
    /// <summary>Patterns of actions that are queries, whatever their HTTP method.</summary>
    public List<string> Queries { get; init; } = [];

    /// <summary>Patterns of actions that are mutations, whatever their HTTP method.</summary>
    public List<string> Mutations { get; init; } = [];

    /// <summary>Whether a pattern has a wildcard, so it may match actions it does not name.</summary>
    public static bool HasWildcard(string pattern) => pattern.Contains('*', StringComparison.Ordinal);

    /// <summary>The key path of an entry, stable when the list is reordered: <c>operations.queries[MyApp.ItemsController.Search]</c>.</summary>
    public static string PathOf(string list, string pattern) => $"operations.{list}[{pattern}]";

    /// <summary>
    /// Refuses an <c>operations</c> that is not a mapping, and a <c>queries</c> or <c>mutations</c>
    /// that is not a list of patterns, before the file is deserialized, with a message that says
    /// what is expected. Unknown keys under <c>operations</c> are SW5001 like any other.
    /// </summary>
    internal static void CheckShape(YamlMappingNode root)
    {
        if (!root.Children.TryGetValue(new YamlScalarNode("operations"), out var operations) || IsEmpty(operations))
            return;
        if (operations is not YamlMappingNode mapping)
        {
            throw new ConfigException(
                "operations must be a mapping with the lists 'queries' and 'mutations', e.g. operations: { queries: [MyApp.Api.ItemsController.Search] }.");
        }

        foreach (var list in new[] { "queries", "mutations" })
        {
            if (!mapping.Children.TryGetValue(new YamlScalarNode(list), out var value) || IsEmpty(value))
                continue;
            if (value is not YamlSequenceNode sequence || sequence.Children.Any(item => item is not YamlScalarNode))
            {
                throw new ConfigException(
                    $"operations.{list} must be a list of patterns, each the full name of a controller, a '.' and an action's method name, "
                    + "e.g. [MyApp.Api.ItemsController.Search].");
            }
        }
    }

    private static bool IsEmpty(YamlNode node) => node is YamlScalarNode { Value: null or "" or "~" or "null" };

    /// <summary>
    /// The lists without nulls, with every entry checked (ADR 0039): an empty entry is refused, as
    /// is a pattern in both lists, since an action is one or the other. A pattern listed twice in
    /// one list is SW5002: the second has no effect.
    /// </summary>
    internal OperationsConfig Validated(List<SignWeaveDiagnostic> warnings)
    {
        var queries = Queries ?? [];
        var mutations = Mutations ?? [];
        foreach (var (list, patterns) in new[] { ("queries", queries), ("mutations", mutations) })
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var pattern in patterns)
            {
                if (string.IsNullOrWhiteSpace(pattern))
                {
                    throw new ConfigException(
                        $"operations.{list} has an empty entry; an entry is the full name of a controller, a '.' and an action's method name, e.g. MyApp.Api.ItemsController.Search.");
                }
                if (!seen.Add(pattern))
                {
                    warnings.Add(new SignWeaveDiagnostic(
                        DiagnosticCatalog.IneffectiveConfigKey,
                        PathOf(list, pattern),
                        $"'{pattern}' is listed twice in operations.{list}; the second entry has no effect. Delete it."));
                }
            }
        }

        if (queries.Intersect(mutations, StringComparer.Ordinal).FirstOrDefault() is { } both)
        {
            throw new ConfigException(
                $"'{both}' is listed in operations.queries and in operations.mutations; an action is a query or a mutation. Keep one of the two entries.");
        }

        return this with { Queries = queries, Mutations = mutations };
    }
}
