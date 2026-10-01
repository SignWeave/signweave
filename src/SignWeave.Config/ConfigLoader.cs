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
            var config = CreateDeserializer().Deserialize<SignWeaveConfig>(yaml)
                ?? new SignWeaveConfig();

            ValidateTargets(config);
            ValidateSerialization(config);

            return config with { Diagnostics = ConfigKeyValidator.Check(yaml) };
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

    private static void ValidateTargets(SignWeaveConfig config)
    {
        var seenNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var target in config.Targets)
        {
            if (string.IsNullOrWhiteSpace(target.Name))
                throw new ConfigException("Every target must declare a non-empty 'name'.");

            if (!seenNames.Add(target.Name))
                throw new ConfigException($"Duplicate target name '{target.Name}' in signweave.yaml.");

            ValidateAdapter(target);
            TargetOptionsSchema.Validate(target);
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
    /// Resolves the serialization property-naming and enum-naming overrides for BOTH surfaces
    /// eagerly so an invalid value fails at config-load time rather than mid-extraction. Only
    /// the REST overrides are consumed downstream today; the SignalR overrides are still
    /// validated here — for symmetric eager validation, so an invalid value is never silently
    /// accepted — but are not yet applied.
    /// </summary>
    private static void ValidateSerialization(SignWeaveConfig config)
    {
        config.Serialization?.Rest?.ResolvePropertyNaming();
        config.Serialization?.Rest?.ResolveEnumNaming();
        config.Serialization?.SignalR?.ResolvePropertyNaming();
        config.Serialization?.SignalR?.ResolveEnumNaming();
    }
}
