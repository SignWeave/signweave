namespace SignWeave.Core.IR;

/// <summary>
/// JSON-serialization conventions used by the source ASP.NET project.
/// REST and SignalR can be configured independently; both are modeled.
/// </summary>
public sealed record SerializationContext
{
    public required JsonContext Rest { get; init; }

    public required JsonContext SignalR { get; init; }

    /// <summary>
    /// The context a type is written and read with (ADR 0036): <see cref="SignalR"/> for a type
    /// only hubs use, else <see cref="Rest"/>. Of a type both use the two agree on everything
    /// the type's form depends on.
    /// </summary>
    public JsonContext Of(TypeDefinition type) => type.Surfaces == JsonSurfaces.Hubs ? SignalR : Rest;
}

public sealed record JsonContext
{
    public required NamingConvention PropertyNaming { get; init; }

    /// <summary>
    /// Default naming convention applied to string-serialized enums when the
    /// enum itself does not declare its own naming. Extracted from
    /// <c>JsonStringEnumConverter</c> arguments.
    /// </summary>
    public required NamingConvention DefaultEnumNaming { get; init; }

    /// <summary>
    /// When the serializer leaves a property out of what it writes
    /// (<c>JsonSerializerOptions.DefaultIgnoreCondition</c>). A <c>[JsonIgnore(Condition = …)]</c>
    /// on a property wins over it; what both come to for a field is
    /// <see cref="FieldShape.MayBeOmittedByServer"/> (ADR 0033).
    /// </summary>
    public IgnoreCondition DefaultIgnoreCondition { get; init; }

    /// <summary>
    /// Whether the serializer leaves out of what it writes a property it has no setter for
    /// (<c>JsonSerializerOptions.IgnoreReadOnlyProperties</c>), unless the property is a
    /// collection. What it comes to for a field is <see cref="FieldShape.IsWrittenByServer"/>
    /// (ADR 0042).
    /// </summary>
    public bool IgnoreReadOnlyProperties { get; init; }

    /// <summary>
    /// Whether the serializer leaves a <c>readonly</c> field out of what it writes
    /// (<c>JsonSerializerOptions.IgnoreReadOnlyFields</c>), also one with <c>[JsonInclude]</c>
    /// (ADR 0042).
    /// </summary>
    public bool IgnoreReadOnlyFields { get; init; }

    public bool StringEnumsEnabled { get; init; }

    /// <summary>
    /// Whether the serializer writes and reads every public field
    /// (<c>JsonSerializerOptions.IncludeFields</c>). A field with <c>[JsonInclude]</c> is on the
    /// wire either way (ADR 0042).
    /// </summary>
    public bool IncludeFields { get; init; }

    /// <summary>
    /// How the serializer writes numbers (<c>JsonSerializerOptions.NumberHandling</c>, ADR 0042).
    /// Only what changes what it writes counts: <c>AllowReadingFromString</c>, which the web
    /// defaults set, changes nothing here.
    /// </summary>
    public NumberWireFormat NumberFormat { get; init; }
}

/// <summary>
/// How the server writes a number (ADR 0042). The flags of <c>JsonNumberHandling</c> that
/// change what is written; the ones that change only what is read are left out.
/// </summary>
[Flags]
public enum NumberWireFormat
{
    /// <summary>A JSON number: <c>7</c>.</summary>
    Number = 0,

    /// <summary>A JSON string with the number: <c>"7"</c> (<c>WriteAsString</c>). A <c>double</c> or <c>float</c> also writes <c>"NaN"</c>, <c>"Infinity"</c> and <c>"-Infinity"</c>.</summary>
    String = 1,

    /// <summary>A <c>double</c> or <c>float</c> writes <c>NaN</c> and the infinities as <c>"NaN"</c>, <c>"Infinity"</c>, <c>"-Infinity"</c> (<c>AllowNamedFloatingPointLiterals</c>); other numbers stay numbers.</summary>
    NamedFloatingPointLiterals = 2,
}

/// <summary>Which primitives <see cref="NumberWireFormat"/> is about (ADR 0042).</summary>
public static class NumberKinds
{
    /// <summary>True for the primitives System.Text.Json writes as JSON numbers.</summary>
    public static bool IsNumber(PrimitiveKind kind) => kind is PrimitiveKind.Byte or PrimitiveKind.SByte
        or PrimitiveKind.Int16 or PrimitiveKind.UInt16 or PrimitiveKind.Int32 or PrimitiveKind.UInt32
        or PrimitiveKind.Int64 or PrimitiveKind.UInt64 or PrimitiveKind.Single or PrimitiveKind.Double or PrimitiveKind.Decimal;

    /// <summary>True for <c>float</c> and <c>double</c>, which have <c>NaN</c> and the infinities.</summary>
    public static bool IsFloating(PrimitiveKind kind) => kind is PrimitiveKind.Single or PrimitiveKind.Double;

    /// <summary>
    /// True if a value of <paramref name="type"/> has a number anywhere a number handling applies:
    /// the type itself, an element, a dictionary value, a type argument. Never a dictionary key.
    /// </summary>
    public static bool Holds(TypeRef type, Func<PrimitiveKind, bool> kind) => type switch
    {
        PrimitiveRef primitive => kind(primitive.Kind),
        ArrayTypeRef array => Holds(array.Element, kind),
        ListTypeRef list => Holds(list.Element, kind),
        MapTypeRef map => Holds(map.Value, kind),
        NamedTypeRef named => named.TypeArguments.Any(a => Holds(a, kind)),
        _ => false,
    };

    /// <summary>
    /// The format that matters for a value of <paramref name="type"/>: none where it holds no
    /// number, and no named literals where it holds no <c>float</c> or <c>double</c>.
    /// </summary>
    public static NumberWireFormat For(TypeRef type, NumberWireFormat format)
    {
        if (format == NumberWireFormat.Number || !Holds(type, IsNumber))
            return NumberWireFormat.Number;
        return Holds(type, IsFloating) ? format : format & ~NumberWireFormat.NamedFloatingPointLiterals;
    }
}

/// <summary>
/// When the serializer leaves a property out of the JSON it writes. Only the conditions that
/// are about a value: <c>Always</c>, <c>WhenReading</c> and <c>WhenWriting</c> say whether a
/// property is read or written at all (<see cref="FieldShape.IsReadByServer"/>,
/// <see cref="FieldShape.IsWrittenByServer"/>).
/// </summary>
public enum IgnoreCondition
{
    /// <summary>Every property is written, a <c>null</c> as <c>null</c>.</summary>
    Never,

    /// <summary>A property whose value is <c>null</c> is left out.</summary>
    WhenWritingNull,

    /// <summary>A property whose value is <c>null</c> or its value type's default is left out.</summary>
    WhenWritingDefault,
}
