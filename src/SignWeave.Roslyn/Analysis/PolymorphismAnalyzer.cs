using Microsoft.CodeAnalysis;
using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;

namespace SignWeave.Roslyn.Analysis;

/// <summary>
/// Detects discriminated-union shape on a record (via System.Text.Json
/// <c>[JsonPolymorphic]</c> + <c>[JsonDerivedType]</c>), and refuses a hierarchy the serializer
/// refuses (ADR 0010, addendum).
/// </summary>
/// <remarks>
/// The discriminator property name belongs to the declared base: a variant that is polymorphic
/// itself, with a name of its own, is written with the base's discriminator wherever the base is
/// the declared type, and with its own where it is (<c>NestedPolymorphismPremiseTests</c>). Every
/// union is uniform by itself, so a variant's own <c>[JsonPolymorphic]</c> is no conflict.
/// </remarks>
internal static class PolymorphismAnalyzer
{
    private const string JsonPolymorphicAttributeFullName = "System.Text.Json.Serialization.JsonPolymorphicAttribute";
    private const string JsonDerivedTypeAttributeFullName = "System.Text.Json.Serialization.JsonDerivedTypeAttribute";
    private const string DefaultDiscriminatorPropertyName = "$type";

    /// <summary>Whether the type declares <c>[JsonPolymorphic]</c> itself.</summary>
    public static bool IsPolymorphic(INamedTypeSymbol type) => FindAttribute(type, JsonPolymorphicAttributeFullName) is not null;

    /// <summary>
    /// If <paramref name="baseType"/> is the head of a JSON-polymorphic discriminated union,
    /// returns the union shape. Returns <c>null</c> for types without <c>[JsonPolymorphic]</c>,
    /// or with a polymorphic shape we don't model in v1 (e.g. integer discriminators).
    /// </summary>
    /// <param name="baseType">The type.</param>
    /// <param name="wireName">
    /// The wire name of a property under the serializer's naming policy, to find a discriminator
    /// that is named like a property; null to skip that check.
    /// </param>
    /// <exception cref="ExtractionException">
    /// Thrown for a hierarchy the serializer refuses when it first meets the type: a derived type
    /// that is not one of the base, a type or a discriminator listed twice, a discriminator named
    /// like a property.
    /// </exception>
    public static UnionInfo? Analyze(INamedTypeSymbol baseType, Func<IPropertySymbol, string>? wireName = null)
    {
        var basePolymorphicAttr = FindAttribute(baseType, JsonPolymorphicAttributeFullName);
        if (basePolymorphicAttr is null)
            return null;

        var baseDiscriminatorPropertyName = ReadNamed<string>(basePolymorphicAttr, "TypeDiscriminatorPropertyName")
            ?? DefaultDiscriminatorPropertyName;

        var variants = new List<UnionVariantInfo>();
        var types = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        var discriminators = new HashSet<string>(StringComparer.Ordinal);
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

            // What the serializer refuses with an InvalidOperationException when it first
            // serializes the base: the application cannot send or receive such a type at all.
            if (!DerivesFrom(derivedType, baseType))
                throw Refused(baseType, $"lists '{derivedType.ToDisplayString()}', which does not derive from it");
            if (!types.Add(derivedType))
                throw Refused(baseType, $"lists '{derivedType.ToDisplayString()}' twice");
            if (!discriminators.Add(discriminator))
                throw Refused(baseType, $"has the discriminator '{discriminator}' twice");

            variants.Add(new UnionVariantInfo(derivedType, discriminator));
        }

        if (variants.Count == 0)
            return null;

        if (wireName is not null)
        {
            foreach (var type in variants.Select(v => v.VariantType).Prepend(baseType))
            {
                if (PublicProperties(type).FirstOrDefault(p => wireName(p) == baseDiscriminatorPropertyName) is { } clash)
                {
                    throw Refused(baseType,
                        $"writes its discriminator as '{baseDiscriminatorPropertyName}', which is the wire name of the property '{clash.ContainingType.ToDisplayString()}.{clash.Name}'");
                }
            }
        }

        return new UnionInfo(baseDiscriminatorPropertyName, variants)
        {
            UnknownDerivedTypes = ReadNamed<int?>(basePolymorphicAttr, "UnknownDerivedTypeHandling") switch
            {
                1 => UnknownDerivedTypeHandling.FallBackToBaseType,
                2 => UnknownDerivedTypeHandling.FallBackToNearestAncestor,
                _ => UnknownDerivedTypeHandling.FailSerialization,
            },
            IgnoresUnrecognizedDiscriminators = ReadNamed<bool?>(basePolymorphicAttr, "IgnoreUnrecognizedTypeDiscriminators") ?? false,
        };
    }

    private static ExtractionException Refused(INamedTypeSymbol baseType, string what)
        => new($"The polymorphic type '{baseType.ToDisplayString()}' {what}. System.Text.Json refuses such a type the first time it serializes it, "
            + "so no request or response with it can succeed; fix its [JsonPolymorphic] and [JsonDerivedType] attributes (see ADR 0010).");

    private static bool DerivesFrom(INamedTypeSymbol type, INamedTypeSymbol baseType)
    {
        if (baseType.TypeKind == TypeKind.Interface)
            return type.AllInterfaces.Any(i => SymbolEqualityComparer.Default.Equals(i.OriginalDefinition, baseType.OriginalDefinition));

        for (var current = type.BaseType; current is not null; current = current.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(current.OriginalDefinition, baseType.OriginalDefinition))
                return true;
        }

        return false;
    }

    private static IEnumerable<IPropertySymbol> PublicProperties(INamedTypeSymbol type)
    {
        for (INamedTypeSymbol? current = type; current is not null && current.SpecialType != SpecialType.System_Object; current = current.BaseType)
        {
            foreach (var property in current.GetMembers().OfType<IPropertySymbol>())
            {
                if (property is { DeclaredAccessibility: Accessibility.Public, IsStatic: false, IsIndexer: false }
                    && !property.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "System.Text.Json.Serialization.JsonIgnoreAttribute"
                        && (a.NamedArguments.Length == 0 || a.NamedArguments.Any(n => n is { Key: "Condition", Value.Value: 1 }))))
                {
                    yield return property;
                }
            }
        }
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

    private static T? ReadNamed<T>(AttributeData attr, string name)
    {
        foreach (var named in attr.NamedArguments)
        {
            if (named.Key == name && named.Value.Value is { } value)
                return (T)value;
        }
        return default;
    }
}

internal sealed record UnionInfo(
    string DiscriminatorPropertyName,
    IReadOnlyList<UnionVariantInfo> Variants)
{
    public UnknownDerivedTypeHandling UnknownDerivedTypes { get; init; }

    public bool IgnoresUnrecognizedDiscriminators { get; init; }
}

internal sealed record UnionVariantInfo(
    INamedTypeSymbol VariantType,
    string Discriminator);
