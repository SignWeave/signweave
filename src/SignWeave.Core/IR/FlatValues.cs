namespace SignWeave.Core.IR;

/// <summary>How a query or a form carries a value of a type (ADR 0033, addendum of #290).</summary>
public enum FlatValueKind
{
    /// <summary>Nothing a client can send in a query or a form: an object, a collection of objects, a file.</summary>
    None,

    /// <summary>One value, written as its text: a primitive, a <c>byte[]</c> (one Base64 value), an enum, a type the model has no definition for.</summary>
    Value,

    /// <summary>A collection of values: one repeated key per element.</summary>
    Values,

    /// <summary>
    /// A dictionary whose keys are values and whose values are values or collections of values:
    /// numbered pairs, <c>map[0].Key=…&amp;map[0].Value=…</c>, and <c>map=</c> for an empty one.
    /// </summary>
    Dictionary,
}

/// <summary>
/// The one table of what a query or a form can carry, which the builders of the adapters ask:
/// they refuse to write a value that is <see cref="FlatValueKind.None"/> rather than its
/// <c>String()</c> or <c>ToString()</c>. The extractor decides on the C# types and leaves such a
/// value out with a warning, so a builder never meets one unless the generator has a bug.
/// </summary>
/// <remarks>
/// A type the model has no definition for (a framework enum such as <c>DayOfWeek</c>, which
/// becomes the any-type) is written as its text, as before #290: model binding reads it from
/// that text, and the caller passes it. Only an object the client has a record or a union for
/// is no value: its text is nothing the server reads.
/// </remarks>
public static class FlatValues
{
    /// <summary>How a query or a form carries <paramref name="type"/>.</summary>
    /// <param name="type">The type of the parameter, the member or the field.</param>
    /// <param name="isObject">Whether a named type is an object of the model: a record or a union.</param>
    public static FlatValueKind KindOf(TypeRef type, Func<TypeId, bool> isObject) => type switch
    {
        _ when IsValue(type, isObject) => FlatValueKind.Value,
        ArrayTypeRef { Element: var element } when IsValue(element, isObject) => FlatValueKind.Values,
        ListTypeRef { Element: var element } when IsValue(element, isObject) => FlatValueKind.Values,
        MapTypeRef map when IsValue(map.Key, isObject) && KindOf(map.Value, isObject) is FlatValueKind.Value or FlatValueKind.Values => FlatValueKind.Dictionary,
        _ => FlatValueKind.None,
    };

    /// <summary>Whether <paramref name="type"/> is one value written as its text: any primitive, or a named type that is no object of the model.</summary>
    public static bool IsValue(TypeRef type, Func<TypeId, bool> isObject) => type switch
    {
        PrimitiveRef => true,
        NamedTypeRef named => !isObject(named.Target),
        // A collection, a dictionary, a file, a type parameter: none is one value.
        _ => false,
    };

    /// <summary>Whether <paramref name="definition"/> is an object of the model, which no query value stands for.</summary>
    public static bool IsObject(TypeDefinition? definition) => definition is RecordType or UnionType;

    /// <summary>The element of a collection, or null for any other type.</summary>
    public static TypeRef? ElementOf(TypeRef type) => type switch
    {
        ArrayTypeRef array => array.Element,
        ListTypeRef list => list.Element,
        _ => null,
    };

    /// <summary>Whether the elements of a collection may be null; false for any other type.</summary>
    public static bool ElementNullable(TypeRef type) => type switch
    {
        ArrayTypeRef array => array.ElementNullable,
        ListTypeRef list => list.ElementNullable,
        _ => false,
    };
}
