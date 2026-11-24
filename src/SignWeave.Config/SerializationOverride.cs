using SignWeave.Core.IR;

namespace SignWeave.Config;

public sealed record SerializationOverride
{
    public SurfaceOverride? Rest { get; init; }
    public SurfaceOverride? SignalR { get; init; }
}

public sealed record SurfaceOverride
{
    public string? PropertyNaming { get; init; }
    public string? EnumNaming { get; init; }

    /// <summary>
    /// The serializer's <c>DefaultIgnoreCondition</c>: <c>never</c>, <c>whenWritingNull</c> or
    /// <c>whenWritingDefault</c> (ADR 0033).
    /// </summary>
    public string? DefaultIgnoreCondition { get; init; }

    /// <summary>
    /// Resolves <see cref="PropertyNaming"/> to a <see cref="NamingConvention"/>.
    /// Returns <c>null</c> when unset (no override; detection is left untouched).
    /// Throws <see cref="ConfigException"/> for an unrecognised value.
    /// </summary>
    public NamingConvention? ResolvePropertyNaming()
        => NamingConventionOverride.Resolve(PropertyNaming);

    /// <summary>
    /// Resolves <see cref="EnumNaming"/> to a <see cref="NamingConvention"/>.
    /// Returns <c>null</c> when unset (no override; detection is left untouched).
    /// Throws <see cref="ConfigException"/> for an unrecognised value. Setting this
    /// value is also the signal that string (not numeric) enums are wanted — see
    /// <c>JsonOptionsDetector.BuildJsonContext</c>.
    /// </summary>
    public NamingConvention? ResolveEnumNaming()
        => NamingConventionOverride.Resolve(EnumNaming, "enumNaming");

    /// <summary>
    /// Resolves <see cref="DefaultIgnoreCondition"/>. Returns <c>null</c> when unset (no
    /// override; detection is left untouched). Throws <see cref="ConfigException"/> for an
    /// unrecognised value. Matching ignores case.
    /// </summary>
    public IgnoreCondition? ResolveDefaultIgnoreCondition()
    {
        if (string.IsNullOrWhiteSpace(DefaultIgnoreCondition))
            return null;

        return DefaultIgnoreCondition.Trim().ToLowerInvariant() switch
        {
            "never" => IgnoreCondition.Never,
            "whenwritingnull" => IgnoreCondition.WhenWritingNull,
            "whenwritingdefault" => IgnoreCondition.WhenWritingDefault,
            _ => throw new ConfigException(
                $"Unrecognised serialization defaultIgnoreCondition override '{DefaultIgnoreCondition}'. "
                + "Expected one of: never, whenWritingNull, whenWritingDefault."),
        };
    }
}

/// <summary>
/// Parses the user-facing <c>serialization.*.propertyNaming</c>/<c>enumNaming</c> strings
/// from <c>signweave.yaml</c> into the IR <see cref="NamingConvention"/> enum.
/// Matching is case-insensitive and tolerant of <c>_</c>/<c>-</c> separators so
/// <c>snake_case</c>, <c>snakeCase</c> and <c>SnakeCase</c> are all accepted.
/// </summary>
internal static class NamingConventionOverride
{
    public static NamingConvention? Resolve(string? value, string fieldName = "propertyNaming")
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        var normalized = value.Trim().Replace("_", "").Replace("-", "").ToLowerInvariant();
        return normalized switch
        {
            "screamingkebabcase" or "kebabcaseupper" => NamingConvention.ScreamingKebabCase,
            "aswritten" or "none" => NamingConvention.AsWritten,
            "camelcase" or "camel" => NamingConvention.CamelCase,
            "pascalcase" or "pascal" => NamingConvention.PascalCase,
            "snakecase" or "snake" or "snakecaselower" => NamingConvention.SnakeCase,
            "kebabcase" or "kebab" or "kebabcaselower" => NamingConvention.KebabCase,
            "screamingsnakecase" or "snakecaseupper" => NamingConvention.ScreamingSnakeCase,
            _ => throw new ConfigException(
                $"Unrecognised serialization {fieldName} override '{value}'. "
                + "Expected one of: asWritten, camelCase, PascalCase, snake_case, kebab-case, "
                + "SCREAMING_SNAKE_CASE, SCREAMING-KEBAB-CASE."),
        };
    }
}
