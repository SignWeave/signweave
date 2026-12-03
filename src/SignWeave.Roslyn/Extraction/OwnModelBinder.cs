using Microsoft.CodeAnalysis;

namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// Finds a model binder of its own: one a <c>[ModelBinder(typeof(X))]</c> or
/// <c>[ModelBinder(BinderType = typeof(X))]</c> names. A binder the application registers with a
/// provider cannot be seen in the source.
/// </summary>
internal static class OwnModelBinder
{
    private const string ModelBinder = "Microsoft.AspNetCore.Mvc.ModelBinderAttribute";

    /// <summary>
    /// The model binder of its own that reads a parameter or a property, as C# writes its name,
    /// or null: one a <c>[ModelBinder]</c> names on the symbol, or on its type or a base of the type.
    /// </summary>
    /// <param name="symbol">The parameter or the property.</param>
    /// <param name="type">Its type.</param>
    public static string? Of(ISymbol symbol, ITypeSymbol type)
    {
        if (InheritedAttributes.Of(symbol).Select(BinderOf).FirstOrDefault(b => b is not null) is { } onSymbol)
            return onSymbol;

        // On the type, where it applies to every parameter of that type; inherited by a derived type.
        var underlying = type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T, TypeArguments: [var inner] } ? inner : type;
        for (var current = underlying as INamedTypeSymbol; current is not null; current = current.BaseType)
        {
            if (current.GetAttributes().Select(BinderOf).FirstOrDefault(b => b is not null) is { } onType)
                return onType;
        }
        return null;
    }

    private static bool Is(INamedTypeSymbol? type)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            if (current.ToDisplayString() == ModelBinder)
                return true;
        }
        return false;
    }

    private static string? BinderOf(AttributeData attribute)
        => !Is(attribute.AttributeClass) ? null
            : (attribute.ConstructorArguments.FirstOrDefault(a => a.Kind == TypedConstantKind.Type && a.Value is not null).Value
                ?? attribute.NamedArguments.FirstOrDefault(n => n.Key == "BinderType").Value.Value) is ITypeSymbol binder
                ? binder.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)
                : null;
}
