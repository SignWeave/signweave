using SignWeave.Core.Diagnostics;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using YamlDotNet.RepresentationModel;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace SignWeave.Config;

public static class ConfigLoader
{
    // A fresh deserializer per call: a shared instance is not safe for concurrent first use
    // (it threw "Exception during deserialization" when several threads parsed at once).
    private static IDeserializer CreateDeserializer() => new DeserializerBuilder()
        .WithNamingConvention(CamelCaseNamingConvention.Instance)
        .IgnoreUnmatchedProperties()
        .Build();

    public static SignWeaveConfig Load(string filePath)
    {
        if (!File.Exists(filePath))
            throw new ConfigException($"signweave.yaml not found at '{filePath}'.");

        try
        {
            var yaml = File.ReadAllText(filePath);
            return Parse(yaml);
        }
        catch (ConfigException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new ConfigException($"Failed to load config from '{filePath}': {ex.Message}", ex);
        }
    }

    public static SignWeaveConfig Parse(string yaml)
    {
        if (string.IsNullOrWhiteSpace(yaml))
            return new SignWeaveConfig();

        try
        {
            CheckAliases(yaml);
            CheckShapes(yaml);
            var config = CreateDeserializer().Deserialize<SignWeaveConfig>(yaml)
                ?? new SignWeaveConfig();

            ValidateTargets(config);
            ValidateSerialization(config);
            var responseWarnings = ValidateResponses(config);
            var operationWarnings = new List<SignWeaveDiagnostic>();
            if (config.Operations is { } operations)
                config = config with { Operations = operations.Validated(operationWarnings) };

            return config with { Diagnostics = [.. ConfigKeyValidator.Check(yaml), .. responseWarnings, .. operationWarnings] };
        }
        catch (ConfigException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new ConfigException($"Failed to parse signweave.yaml: {ex.Message}", ex);
        }
    }

    /// <summary>
    /// An alias has to follow its anchor, in the same document (YAML 1.2, 7.1). YamlStream looks
    /// later ones up as well, and as the key of a mapping such an alias ends the process with a
    /// stack overflow, which nothing can catch (#426, YamlDotNet 18.1.2). A value that holds an
    /// alias of itself can do the same, so an anchor counts only from the end of its value. The
    /// events are read without any lookup.
    /// </summary>
    private static void CheckAliases(string yaml)
    {
        var anchors = new HashSet<AnchorName>();
        var open = new Stack<AnchorName>();
        var parser = new Parser(new StringReader(yaml));
        while (parser.MoveNext())
        {
            switch (parser.Current)
            {
                case DocumentStart:
                    anchors.Clear();
                    break;
                case AnchorAlias alias when !anchors.Contains(alias.Value):
                    throw new ConfigException(
                        $"signweave.yaml, line {alias.Start.Line}, column {alias.Start.Column}: the alias '*{alias.Value}' needs a value "
                        + $"with the anchor '&{alias.Value}' that ends before it. A value that is meant to begin with '*' has to be in quotes.");
                case Scalar scalar:
                    anchors.Add(scalar.Anchor);
                    break;
                case MappingStart or SequenceStart:
                    open.Push(((NodeEvent)parser.Current).Anchor);
                    break;
                case MappingEnd or SequenceEnd:
                    anchors.Add(open.Pop());
                    break;
            }
        }
    }

    /// <summary>The shapes the deserializer would refuse without saying what is expected (ADR 0039).</summary>
    private static void CheckShapes(string yaml)
    {
        var stream = new YamlStream();
        stream.Load(new StringReader(yaml));
        if (stream.Documents.Count > 0 && stream.Documents[0].RootNode is YamlMappingNode root)
        {
            OperationsConfig.CheckShape(root);
            ProblemDiscriminatorConfig.CheckShape(root);
            GlobalResponseConfig.CheckShape(root);
        }
    }

    private static void ValidateTargets(SignWeaveConfig config)
    {
        var seenNames = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < config.Targets.Count; i++)
        {
            // A key without entries (renames:) reads as null.
            if (config.Targets[i].Renames is null)
                config.Targets[i] = config.Targets[i] with { Renames = [] };
            var target = config.Targets[i];

            if (string.IsNullOrWhiteSpace(target.Name))
                throw new ConfigException("Every target must declare a non-empty 'name'.");

            if (!seenNames.Add(target.Name))
                throw new ConfigException($"Duplicate target name '{target.Name}' in signweave.yaml.");

            ValidateAdapter(target);
            TargetOptionsSchema.Validate(target);
            ValidateRenames(target);
        }
    }

    /// <summary>
    /// <c>renames</c> (#85): every key names one type by its full name, and every entry gives a
    /// name. Whether the backend has the type, and whether the name can be one for the target's
    /// language, is known at extraction (SW5004, SW5002), as for a <c>[ClientRename]</c>.
    /// </summary>
    private static void ValidateRenames(TargetConfig target)
    {
        var seen = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, name) in target.Renames)
        {
            var path = $"targets[{target.Name}].renames";
            if (string.IsNullOrWhiteSpace(key))
                throw new ConfigException($"{path} has an empty key; a key is the full name of a type, e.g. MyApp.Contracts.OrderDto.");
            if (key.IndexOfAny(['*', '?']) >= 0)
            {
                throw new ConfigException(
                    $"{path}: '{key}' is a pattern; a rename names one type by its full name, e.g. MyApp.Contracts.OrderDto. "
                    + "A pattern would give several types one name.");
            }
            if (string.IsNullOrWhiteSpace(name))
                throw new ConfigException($"{path}: '{key}' has no new name; write the name the type has in the client, e.g. '{key}: Order'.");

            var typeName = TargetConfig.TypeNameKey(key);
            if (seen.TryGetValue(typeName, out var first))
                throw new ConfigException($"{path}: '{first}' and '{key}' name the same type, {typeName}; keep one of them.");
            seen[typeName] = key;
        }
    }

    /// <summary>
    /// A target is a consumer of an adapter (ADR 0022): <c>adapter</c> defaults to the name, so a
    /// name that is no adapter id needs one, and a name that is an adapter id can't use another
    /// adapter (a <c>Targets</c> string with that id must mean the same consumers either way).
    /// </summary>
    private static void ValidateAdapter(TargetConfig target)
    {
        var known = string.Join(", ", Adapters.All);
        if (target.Adapter is null)
        {
            if (!Adapters.IsKnown(target.Name))
            {
                throw new ConfigException(
                    $"Target '{target.Name}' is not an adapter id, so it needs 'adapter: <id>' (one of {known}).");
            }
            return;
        }

        if (!Adapters.IsKnown(target.Adapter))
        {
            var suggestion = Spelling.Suggest(target.Adapter, Adapters.All);
            throw new ConfigException(
                $"Target '{target.Name}' uses unknown adapter '{target.Adapter}' (known: {known})."
                + (suggestion is null ? string.Empty : $" Did you mean '{suggestion}'?"));
        }

        if (Adapters.IsKnown(target.Name) && target.Adapter != target.Name)
        {
            throw new ConfigException(
                $"Target '{target.Name}' is named after an adapter but uses adapter '{target.Adapter}'. "
                + "Give it a name that is not an adapter id.");
        }
    }

    /// <summary>
    /// An entry of <c>responses.global</c> (ADR 0032) must declare something: a type, and at
    /// least one HTTP status, each for one type only. Whether the backend has the type is known
    /// only at extraction, which reports an unknown name as SW5004. A status that is no error
    /// status (4xx, 5xx) is no global arm: it has no effect, which is the returned SW5002.
    /// </summary>
    private static List<SignWeaveDiagnostic> ValidateResponses(SignWeaveConfig config)
    {
        var warnings = new List<SignWeaveDiagnostic>();
        // Resolved eagerly, so an unknown value fails the load and not the extraction.
        config.Responses?.ResolveEmptyErrorBody();
        config.Responses?.ResolveInvalidModelState();
        config.Responses?.ResolveFallbackAuthorization();
        config.Responses?.ResolveControllerAuthorization();
        config.Responses?.ResolveProblemDetailsOrder();
        // A key without entries (problemDiscriminator:) reads as null, as if absent.
        config.Responses?.ProblemDiscriminator?.Validate();

        var seen = new HashSet<int>();
        var entries = config.Responses?.Global ?? [];
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            var path = $"responses.global[{i}]";
            if (string.IsNullOrWhiteSpace(entry?.Type))
                throw new ConfigException($"{path} needs a 'type': the full name of the body type, e.g. MyApp.ApiError.");
            if (entry.Statuses is not { Count: > 0 })
                throw new ConfigException($"{path} needs at least one status in 'statuses', e.g. [400, 500].");
            entry.ResolveScope(i);

            foreach (var status in entry.Statuses)
            {
                if (status is < 100 or > 599)
                    throw new ConfigException($"{path}: {status} is not an HTTP status (100 to 599).");
                if (!seen.Add(status))
                    throw new ConfigException($"{path}: status {status} is declared twice in responses.global; a status has one body.");
            }

            var notErrors = entry.Statuses.Where(s => !GlobalResponseConfig.IsErrorStatus(s)).ToList();
            if (notErrors.Count > 0)
            {
                warnings.Add(new SignWeaveDiagnostic(
                    DiagnosticCatalog.IneffectiveConfigKey,
                    $"{path}.statuses",
                    $"{string.Join(", ", notErrors)} {(notErrors.Count == 1 ? "is no error status" : "are no error statuses")} and {(notErrors.Count == 1 ? "has" : "have")} no effect: "
                    + "a global arm is declared for 400 to 599 only. What an operation answers on success is declared by its action."));
            }
        }
        return warnings;
    }

    /// <summary>
    /// Resolves the serialization property-naming and enum-naming overrides for BOTH surfaces
    /// eagerly so an invalid value fails at config-load time rather than mid-extraction. The
    /// REST overrides apply to the controllers' options, the SignalR overrides to the hubs'
    /// (ADR 0036).
    /// </summary>
    private static void ValidateSerialization(SignWeaveConfig config)
    {
        config.Serialization?.Rest?.ResolvePropertyNaming();
        config.Serialization?.Rest?.ResolveEnumNaming();
        config.Serialization?.SignalR?.ResolvePropertyNaming();
        config.Serialization?.SignalR?.ResolveEnumNaming();
        config.Serialization?.Rest?.ResolveDefaultIgnoreCondition();
        config.Serialization?.SignalR?.ResolveDefaultIgnoreCondition();
    }
}
