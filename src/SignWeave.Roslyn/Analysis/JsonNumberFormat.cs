using Microsoft.CodeAnalysis;
using SignWeave.Core.IR;

namespace SignWeave.Roslyn.Analysis;

/// <summary>
/// How System.Text.Json writes the numbers of a member (ADR 0042).
/// </summary>
/// <remarks>
/// <list type="bullet">
///   <item><b>On the member:</b> <c>[JsonNumberHandling]</c> on a property or field replaces
///   the handling of the type and of the options for that member. The serializer accepts it only
///   on a number or a collection of numbers.</item>
///   <item><b>On the type:</b> <c>[JsonNumberHandling]</c> on a class applies to the members of
///   that class that are numbers or collections of numbers, its inherited ones too. It is not
///   inherited: a derived class without the attribute writes plain numbers.</item>
///   <item><b>In the options:</b> <c>NumberHandling</c> applies to every number the options
///   write, also inside generic types.</item>
/// </list>
/// Only <c>WriteAsString</c> and <c>AllowNamedFloatingPointLiterals</c> change what is written.
/// The premise is <c>NumberHandlingRoundTripTests</c>, which asks the real serializer.
/// </remarks>
internal static class JsonNumberFormat
{
    private const string Attribute = "System.Text.Json.Serialization.JsonNumberHandlingAttribute";

    // The flags of System.Text.Json.Serialization.JsonNumberHandling.
    private const int WriteAsString = 2;
    private const int AllowNamedFloatingPointLiterals = 4;

    /// <summary>
    /// The format of a member of <paramref name="type"/> that the serializer writes for
    /// <paramref name="serialized"/>, the record whose field it is.
    /// </summary>
    /// <param name="member">The property or field.</param>
    /// <param name="type">The member's type in the model.</param>
    /// <param name="serialized">The type being written: the record, or the record a base is flattened into.</param>
    /// <param name="options">The format of the options.</param>
    public static NumberWireFormat Of(ISymbol member, TypeRef type, INamedTypeSymbol serialized, NumberWireFormat options)
    {
        var format = Declared(member) is { } own ? own
            : Declared(serialized) is { } typeLevel && HoldsNumberDirectly(type) ? typeLevel
            : options;
        return NumberKinds.For(type, format);
    }

    /// <summary>The format <c>[JsonNumberHandling]</c> on <paramref name="symbol"/> gives; null where it has none.</summary>
    public static NumberWireFormat? Declared(ISymbol symbol)
    {
        var attribute = symbol.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == Attribute);
        if (attribute is not { ConstructorArguments: [{ Value: int flags }] })
            return null;

        var format = NumberWireFormat.Number;
        if ((flags & WriteAsString) != 0)
            format |= NumberWireFormat.String;
        if ((flags & AllowNamedFloatingPointLiterals) != 0)
            format |= NumberWireFormat.NamedFloatingPointLiterals;
        return format;
    }

    /// <summary>A number, or an array, list or dictionary of numbers: what an attribute applies to.</summary>
    private static bool HoldsNumberDirectly(TypeRef type) => type switch
    {
        PrimitiveRef primitive => NumberKinds.IsNumber(primitive.Kind),
        ArrayTypeRef { Element: PrimitiveRef element } => NumberKinds.IsNumber(element.Kind),
        ListTypeRef { Element: PrimitiveRef element } => NumberKinds.IsNumber(element.Kind),
        MapTypeRef { Value: PrimitiveRef value } => NumberKinds.IsNumber(value.Kind),
        _ => false,
    };
}
