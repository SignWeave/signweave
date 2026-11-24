using Microsoft.CodeAnalysis;

namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// Tells what MVC calls a complex type (#172): a type it cannot convert from one string. Under
/// <c>[ApiController]</c> a parameter of such a type that names no source is read from the
/// request body; every other one from the route or the query.
/// </summary>
/// <remarks>
/// MVC asks the type's <c>TypeConverter</c> whether it converts from a string, and looks for a
/// way to parse it (<c>ModelMetadata.IsComplexType</c>). Without running the backend's code that
/// is read from the type. Not complex are:
/// <list type="bullet">
///   <item>the simple types of the base class library, and an enum;</item>
///   <item>a type with a public static <c>TryParse(string, out T)</c>, with or without an
///   <c>IFormatProvider</c>;</item>
///   <item>a type that implements <c>IParsable&lt;T&gt;</c> for itself, also explicitly;</item>
///   <item>a type with a <c>[TypeConverter]</c>, its own or a base class's. The converter is
///   taken to convert from a string, as nearly all do; whether it does is in its code.</item>
/// </list>
/// </remarks>
internal static class ComplexTypes
{
    private const string TypeConverterAttribute = "System.ComponentModel.TypeConverterAttribute";
    private const string Parsable = "System.IParsable<TSelf>";

    public static bool IsComplex(ITypeSymbol type)
    {
        type = Underlying(type);
        if (type.TypeKind == TypeKind.Enum)
            return false;

        switch (type.SpecialType)
        {
            case SpecialType.System_Boolean or SpecialType.System_Char or SpecialType.System_String:
            case SpecialType.System_SByte or SpecialType.System_Byte or SpecialType.System_Int16 or SpecialType.System_UInt16:
            case SpecialType.System_Int32 or SpecialType.System_UInt32 or SpecialType.System_Int64 or SpecialType.System_UInt64:
            case SpecialType.System_Single or SpecialType.System_Double or SpecialType.System_Decimal or SpecialType.System_DateTime:
                return false;
        }

        if (type is not INamedTypeSymbol named)
            return true;

        // Converted by a TypeConverter of the base class library, without a way to parse them.
        if (named.ToDisplayString() is "System.Uri" or "System.Globalization.CultureInfo")
            return false;

        return !CanBeParsed(named) && !HasTypeConverter(named);
    }

    /// <summary>
    /// Whether the framework reads the type from one text and a client has no type of its own
    /// for it: it is not complex, no enum, and none of the types the model has a primitive for.
    /// The backend's own <c>TryParse</c> or type converter decides what the text is, so such a
    /// parameter is a string the caller writes in the form the type parses.
    /// </summary>
    public static bool IsReadFromText(ITypeSymbol type)
    {
        type = Underlying(type);
        return type.TypeKind != TypeKind.Enum && !TypeRefBuilder.IsPrimitive(type) && !IsComplex(type);
    }

    private static ITypeSymbol Underlying(ITypeSymbol type)
        => type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T, TypeArguments: [var underlying] } ? underlying : type;

    private static bool CanBeParsed(INamedTypeSymbol type)
    {
        // IParsable<T> for itself: a static abstract member, which an explicit implementation
        // satisfies without a public method of that name.
        if (type.AllInterfaces.Any(i => i.OriginalDefinition.ToDisplayString() == Parsable
                && SymbolEqualityComparer.Default.Equals(i.TypeArguments[0].WithNullableAnnotation(NullableAnnotation.None), type.WithNullableAnnotation(NullableAnnotation.None))))
        {
            return true;
        }

        return type.GetMembers("TryParse").OfType<IMethodSymbol>().Any(method => IsTryParse(method, type));
    }

    /// <summary>
    /// <c>public static bool TryParse(string, out T)</c>, or the same with an
    /// <c>IFormatProvider</c> in between: what the framework binds a value with.
    /// </summary>
    private static bool IsTryParse(IMethodSymbol method, INamedTypeSymbol type)
        => method is { IsStatic: true, DeclaredAccessibility: Accessibility.Public, ReturnType.SpecialType: SpecialType.System_Boolean }
            && method.Parameters.Length is 2 or 3
            && method.Parameters[0].Type.SpecialType == SpecialType.System_String
            && method.Parameters[^1] is { RefKind: RefKind.Out } result
            && SymbolEqualityComparer.Default.Equals(result.Type.WithNullableAnnotation(NullableAnnotation.None), type.WithNullableAnnotation(NullableAnnotation.None))
            && (method.Parameters.Length == 2 || method.Parameters[1].Type is { Name: "IFormatProvider", ContainingNamespace.Name: "System" });

    private static bool HasTypeConverter(INamedTypeSymbol type)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            if (current.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == TypeConverterAttribute))
                return true;
        }
        return false;
    }
}
