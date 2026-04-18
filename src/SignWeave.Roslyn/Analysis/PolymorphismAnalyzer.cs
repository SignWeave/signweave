using Microsoft.CodeAnalysis;
using SignWeave.Roslyn.Extraction;

namespace SignWeave.Roslyn.Analysis;

/// <summary>
/// Detects discriminated-union shape on a record (via System.Text.Json
/// <c>[JsonPolymorphic]</c> + <c>[JsonDerivedType]</c>) and validates it
/// against ADR 0010 (uniform discriminator property name across variants).
/// </summary>
internal static class PolymorphismAnalyzer
{
    private const string JsonPolymorphicAttributeFullName = "System.Text.Json.Serialization.JsonPolymorphicAttribute";
    private const string JsonDerivedTypeAttributeFullName = "System.Text.Json.Serialization.JsonDerivedTypeAttribute";
    private const string DefaultDiscriminatorPropertyName = "$type";

    /// <summary>
    /// If <paramref name="baseType"/> is the abstract head of a JSON-polymorphic
    /// discriminated union, returns the union shape. Returns <c>null</c> for
    /// types without <c>[JsonPolymorphic]</c>, or with a polymorphic shape we
    /// don't model in v1 (e.g. integer discriminators, single-variant unions).
    /// </summary>
    /// <exception cref="ExtractionException">
    /// Thrown when a derived type overrides <c>TypeDiscriminatorPropertyName</c>
    /// with a value that conflicts with the base — see ADR 0010.
    /// </exception>
    public static UnionInfo? Analyze(INamedTypeSymbol baseType)
    {
        var basePolymorphicAttr = FindAttribute(baseType, JsonPolymorphicAttributeFullName);
        if (basePolymorphicAttr is null)
            return null;

        var baseDiscriminatorPropertyName = ReadDiscriminatorPropertyName(basePolymorphicAttr)
            ?? DefaultDiscriminatorPropertyName;

        var variants = new List<UnionVariantInfo>();
        foreach (var attr in baseType.GetAttributes())
        {
            if (attr.AttributeClass?.ToDisplayString() != JsonDerivedTypeAttributeFullName)
                continue;

            // Constructor signatures we care about:
            //   (Type derivedType, string typeDiscriminator)
            //   (Type derivedType, int typeDiscriminator)   -- not modelled in v1
            //   (Type derivedType)                          -- bare; not modelled
            if (attr.ConstructorArguments.Length < 2)
                continue;

            if (attr.ConstructorArguments[0].Value is not INamedTypeSymbol derivedType)
                continue;

            if (attr.ConstructorArguments[1].Value is not string discriminator)
                continue;   // skip integer discriminators in v1

            // ADR 0010 enforcement: if the derived type itself carries
            // [JsonPolymorphic] with a non-matching property name, reject.
            var derivedPolymorphicAttr = FindAttribute(derivedType, JsonPolymorphicAttributeFullName);
            if (derivedPolymorphicAttr is not null)
            {
                var derivedPropertyName = ReadDiscriminatorPropertyName(derivedPolymorphicAttr);
                if (derivedPropertyName is not null
                    && !string.Equals(derivedPropertyName, baseDiscriminatorPropertyName, StringComparison.Ordinal))
                {
                    throw new ExtractionException(
                        $"Polymorphic union '{baseType.ToDisplayString()}' uses discriminator property "
                        + $"'{baseDiscriminatorPropertyName}', but variant '{derivedType.ToDisplayString()}' "
                        + $"declares its own [JsonPolymorphic] with property '{derivedPropertyName}'. "
                        + "All variants must share a single discriminator property name (see ADR 0010).");
                }
            }

            variants.Add(new UnionVariantInfo(derivedType, discriminator));
        }

        if (variants.Count == 0)
            return null;

        return new UnionInfo(baseDiscriminatorPropertyName, variants);
    }

    private static AttributeData? FindAttribute(INamedTypeSymbol type, string fullName)
    {
        foreach (var attr in type.GetAttributes())
        {
            if (attr.AttributeClass?.ToDisplayString() == fullName)
                return attr;
        }
        return null;
    }

    private static string? ReadDiscriminatorPropertyName(AttributeData attr)
    {
        foreach (var named in attr.NamedArguments)
        {
            if (named.Key == "TypeDiscriminatorPropertyName"
                && named.Value.Value is string s)
            {
                return s;
            }
        }
        return null;
    }
}

internal sealed record UnionInfo(
    string DiscriminatorPropertyName,
    IReadOnlyList<UnionVariantInfo> Variants);

internal sealed record UnionVariantInfo(
    INamedTypeSymbol VariantType,
    string Discriminator);
