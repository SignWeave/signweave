using System.Reflection;
using SignWeave.Core.Diagnostics;
using YamlDotNet.RepresentationModel;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace SignWeave.Config;

/// <summary>
/// Checks every key of a <c>signweave.yaml</c> against the config model (#48, ADR 0022): a key the
/// model doesn't know is SW5001 (with a "did you mean" for near misses), a key the model knows but
/// ignores is SW5002. The schema is read from the model itself, so it can't drift from it.
/// </summary>
internal static class ConfigKeyValidator
{
    private static readonly Dictionary<(Type Holder, string Key), string> IneffectiveKeys = new()
    {
        [(typeof(SignWeaveConfig), "sourceProject")] =
            "has no effect: the backend project always comes from --project or the SignWeaveBackend item. "
            + "It will be removed in 1.0.0-beta.1; delete it.",
        [(typeof(TargetConfig), "extends")] =
            "has no effect: Vue and React build on the TypeScript generator internally. "
            + "It will be removed in 1.0.0-beta.1; delete it.",
    };

    public static IReadOnlyList<SignWeaveDiagnostic> Check(string yaml)
    {
        var stream = new YamlStream();
        stream.Load(new StringReader(yaml));
        if (stream.Documents.Count == 0 || stream.Documents[0].RootNode is not YamlMappingNode root)
            return [];

        var diagnostics = new List<SignWeaveDiagnostic>();
        Walk(root, typeof(SignWeaveConfig), path: string.Empty, diagnostics);
        return diagnostics;
    }

    private static void Walk(YamlMappingNode node, Type type, string path, List<SignWeaveDiagnostic> diagnostics)
    {
        var properties = KeysOf(type);
        foreach (var (keyNode, value) in node.Children)
        {
            if (keyNode is not YamlScalarNode { Value: { } key })
                continue;

            var keyPath = path.Length == 0 ? key : $"{path}.{key}";
            if (!properties.TryGetValue(key, out var property))
            {
                diagnostics.Add(new SignWeaveDiagnostic(
                    DiagnosticCatalog.UnknownConfigKey, keyPath, UnknownKeyMessage(key, properties.Keys)));
                continue;
            }

            if (IneffectiveKeys.TryGetValue((type, key), out var why))
                diagnostics.Add(new SignWeaveDiagnostic(DiagnosticCatalog.IneffectiveConfigKey, keyPath, $"'{key}' {why}"));

            var valueType = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
            if (value is YamlMappingNode mapping && IsConfigRecord(valueType))
            {
                Walk(mapping, valueType, keyPath, diagnostics);
            }
            else if (value is YamlSequenceNode sequence && ElementType(valueType) is { } element && IsConfigRecord(element))
            {
                var index = 0;
                foreach (var item in sequence.Children.OfType<YamlMappingNode>())
                    Walk(item, element, $"{keyPath}[{ItemLabel(item, index++)}]", diagnostics);
            }
            // Other values (scalars, string lists, target options) are validated where they are read.
        }
    }

    private static Dictionary<string, PropertyInfo> KeysOf(Type type)
        => type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.CanWrite && p.GetCustomAttribute<YamlIgnoreAttribute>() is null)
            .ToDictionary(p => CamelCaseNamingConvention.Instance.Apply(p.Name), StringComparer.Ordinal);

    private static bool IsConfigRecord(Type type)
        => type.IsClass && type != typeof(string) && type.Namespace == typeof(SignWeaveConfig).Namespace;

    private static Type? ElementType(Type type)
        => type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>) ? type.GetGenericArguments()[0] : null;

    /// <summary>A list item's <c>name</c>, so <c>targets[web]</c> stays stable when items are reordered.</summary>
    private static string ItemLabel(YamlMappingNode item, int index)
        => item.Children.TryGetValue(new YamlScalarNode("name"), out var name) && name is YamlScalarNode { Value: { Length: > 0 } label }
            ? label
            : index.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static string UnknownKeyMessage(string key, IEnumerable<string> known)
    {
        var suggestion = known
            .Select(k => (Key: k, Distance: Distance(key.ToLowerInvariant(), k.ToLowerInvariant())))
            .Where(c => c.Distance <= Math.Max(1, key.Length / 4))
            .OrderBy(c => c.Distance)
            .Select(c => c.Key)
            .FirstOrDefault();
        return suggestion is null
            ? $"unknown key '{key}' in signweave.yaml; it has no effect."
            : $"unknown key '{key}' in signweave.yaml; it has no effect. Did you mean '{suggestion}'?";
    }

    private static int Distance(string a, string b)
    {
        var previous = Enumerable.Range(0, b.Length + 1).ToArray();
        for (var i = 1; i <= a.Length; i++)
        {
            var current = new int[b.Length + 1];
            current[0] = i;
            for (var j = 1; j <= b.Length; j++)
                current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1), previous[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            previous = current;
        }
        return previous[b.Length];
    }
}
