using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace SignWeave.Roslyn.Analysis;

/// <summary>
/// Derives the orthogonal IsNullable and IsRequired flags for properties and
/// parameters. ADR 0002 documents why these are two separate flags rather than
/// a single tristate.
/// </summary>
internal static class NullabilityAnalyzer
{
    /// <summary>
    /// True if the wire value at this property may be null. Both
    /// reference-type <c>NullableAnnotation.Annotated</c> (NRT-on, <c>string?</c>)
    /// and value-type <c>Nullable&lt;T&gt;</c> (<c>int?</c>) count.
    /// </summary>
    public static bool IsNullable(IPropertySymbol prop) => IsNullable(prop.Type);

    /// <summary>
    /// True if the wire value at this parameter may be null. Same rules as
    /// for properties.
    /// </summary>
    public static bool IsNullable(IParameterSymbol param) => IsNullable(param.Type);

    /// <summary>
    /// True if the JSON key for this property must be present in a payload.
    /// Evaluation order (first match wins):
    /// 1. C# 11 <c>required</c> modifier ⇒ required.
    /// 2. <c>[Required]</c> attribute (System.ComponentModel.DataAnnotations) ⇒ required.
    /// 3. Property is a positional record parameter ⇒ required.
    /// 4. Property has an initializer in source ⇒ NOT required.
    /// 5. Default: required iff the type is non-nullable (reference or value).
    /// </summary>
    public static bool IsRequired(IPropertySymbol prop, INamedTypeSymbol containingType)
    {
        // 1. required modifier
        if (prop.IsRequired)
            return true;

        // 2. [Required] attribute
        if (HasRequiredAttribute(prop))
            return true;

        // 3. Positional record parameter — does the type have a primary constructor
        //    with a parameter matching this property's name?
        if (containingType.IsRecord && IsPositionalRecordParameter(prop, containingType))
            return true;

        // 4. Initializer in source
        if (HasInitializer(prop))
            return false;

        // 5. Default: required iff non-nullable
        return !IsNullable(prop);
    }

    /// <summary>
    /// True if a parameter must be supplied by the caller (no default value).
    /// </summary>
    public static bool IsRequired(IParameterSymbol param) => !param.HasExplicitDefaultValue;

    // ── helpers ──

    private static bool IsNullable(ITypeSymbol type)
    {
        // Reference type with NRT annotation.
        if (type.NullableAnnotation == NullableAnnotation.Annotated)
            return true;

        // Value type wrapped in Nullable<T>.
        if (type is INamedTypeSymbol named
            && named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
            return true;

        return false;
    }

    private static bool HasRequiredAttribute(IPropertySymbol prop)
    {
        foreach (var attr in prop.GetAttributes())
        {
            var name = attr.AttributeClass?.ToDisplayString();
            if (name == "System.ComponentModel.DataAnnotations.RequiredAttribute")
                return true;
        }
        return false;
    }

    private static bool IsPositionalRecordParameter(IPropertySymbol prop, INamedTypeSymbol record)
    {
        // The synthesized backing property of a positional record parameter shares
        // the same name as the parameter and is auto-implemented. Roslyn surfaces
        // the primary-constructor parameters as constructor.Parameters; matching by
        // name (case-sensitive) is sufficient because positional record params
        // produce same-cased properties.
        foreach (var ctor in record.InstanceConstructors)
        {
            // Primary constructor of a positional record has at least one parameter
            // and is the one whose syntax is the record declaration itself.
            if (ctor.DeclaringSyntaxReferences.Length == 0)
                continue;

            foreach (var syntaxRef in ctor.DeclaringSyntaxReferences)
            {
                if (syntaxRef.GetSyntax() is not RecordDeclarationSyntax)
                    continue;

                foreach (var parameter in ctor.Parameters)
                {
                    if (parameter.Name == prop.Name)
                        return true;
                }
            }
        }
        return false;
    }

    private static bool HasInitializer(IPropertySymbol prop)
    {
        foreach (var syntaxRef in prop.DeclaringSyntaxReferences)
        {
            if (syntaxRef.GetSyntax() is PropertyDeclarationSyntax decl
                && decl.Initializer is not null)
            {
                return true;
            }
        }
        return false;
    }
}
