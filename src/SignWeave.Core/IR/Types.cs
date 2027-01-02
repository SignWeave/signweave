namespace SignWeave.Core.IR;

/// <summary>Base for every named type in the IR.</summary>
public abstract record TypeDefinition
{
    public required TypeId Id { get; init; }

    public required string Name { get; init; }

    public string? Namespace { get; init; }

    public string? XmlDoc { get; init; }

    /// <summary>Set when the source type is <c>[Obsolete]</c>.</summary>
    public Obsolescence? Obsolete { get; init; }

    public SourceLocation? Source { get; init; }

    /// <summary>
    /// The directions the type is used in, for the target the model was extracted for
    /// (ADR 0033). <see cref="TypeDirections.None"/> when no position names the type. In an
    /// extracted model that is a record that is only the base of other records: it has no shape
    /// of its own, and its fields are part of theirs. On any other type, as in a model built by
    /// hand, adapters take it as used in both.
    /// </summary>
    public TypeDirections Directions { get; init; }

    /// <summary>
    /// The serializers that write and read the type (ADR 0036): those of the controllers
    /// (<see cref="JsonSurfaces.Rest"/>), of the hubs (<see cref="JsonSurfaces.Hubs"/>), or both.
    /// The type's facts that depend on a serializer's options (the format of an enum, a field the
    /// server may leave out, and in an adapter the wire names a naming policy gives) are those of
    /// <see cref="SerializationContext.Of"/>: the hubs' context for a type only hubs use, else the
    /// controllers'. A type both use is in the model only where both write it alike.
    /// <see cref="JsonSurfaces.None"/> for a type no position names, which is taken as REST's.
    /// </summary>
    public JsonSurfaces Surfaces { get; init; }

    public required FilterMetadata Filter { get; init; }
}

/// <summary>
/// Which serializers of the backend a type crosses the wire with (ADR 0036): the controllers'
/// (<c>AddJsonOptions</c>) and the hubs' (<c>AddJsonProtocol</c>), each with options of its own.
/// </summary>
[Flags]
public enum JsonSurfaces
{
    None = 0,

    /// <summary>A request or response body of an operation, or a type reachable from one.</summary>
    Rest = 1,

    /// <summary>An argument or result of a hub method or a receiver event, or a type reachable from one.</summary>
    Hubs = 2,
}

/// <summary>
/// Where a type is used, seen from the client (ADR 0033). A type is <see cref="Sent"/> when it
/// is reachable from a request body, a query object, a form member, a path or query parameter or
/// a parameter of a hub method the client invokes; it is <see cref="Received"/> when it is
/// reachable from a response body, the result of a hub method or a parameter of a receiver
/// event. A type inherits the directions of every type that references it through a field that
/// crosses the wire in that direction.
/// </summary>
[Flags]
public enum TypeDirections
{
    None = 0,

    /// <summary>The client sends it and the server reads it: the type has a request shape.</summary>
    Sent = 1,

    /// <summary>The server writes it and the client receives it: the type has a response shape.</summary>
    Received = 2,
}

/// <summary>A built-in primitive (string, int, Guid, DateTime, ...).</summary>
public sealed record PrimitiveType : TypeDefinition
{
    public required PrimitiveKind Kind { get; init; }
}

/// <summary>A record, class, or struct DTO with named fields.</summary>
public sealed record RecordType : TypeDefinition
{
    public required IReadOnlyList<FieldShape> Fields { get; init; }

    public IReadOnlyList<TypeParameter> TypeParameters { get; init; } = [];

    /// <summary>Id of the base record if this type inherits from one.</summary>
    public TypeId? BaseType { get; init; }

    /// <summary>
    /// Members the record accepts beyond its declared fields, written at the top level of the
    /// JSON object (C# <c>[JsonExtensionData]</c>). Set only on the record that declares them;
    /// derived records inherit it through <see cref="BaseType"/> (ADR 0016).
    /// </summary>
    public AdditionalProperties? AdditionalProperties { get; init; }

    public required RecordSourceKind SourceKind { get; init; }

    /// <summary>
    /// The source type is <c>abstract</c>: no value of exactly this type exists. A polymorphic
    /// base that is not abstract is a value of its own, which the serializer writes without a
    /// discriminator unless it lists itself (ADR 0010, addendum).
    /// </summary>
    public bool IsAbstract { get; init; }
}

/// <summary>A named enum with wire-format metadata.</summary>
public sealed record EnumType : TypeDefinition
{
    public required EnumWireFormat WireFormat { get; init; }

    public required IReadOnlyList<EnumMember> Members { get; init; }

    /// <summary>
    /// The enum has <c>[Flags]</c>: a value is a combination of members, so it need not be the
    /// number of one. An adapter whose type for an integer enum admits only the members' numbers
    /// has to admit any number here (#211).
    /// </summary>
    public bool IsFlags { get; init; }

    /// <summary>
    /// The integral type the enum is declared with (<c>enum Size : long</c>); <c>int</c> without
    /// one. It decides which numbers a member can have, and an adapter whose language has
    /// underlying types declares it (#234).
    /// </summary>
    public EnumUnderlyingType UnderlyingType { get; init; } = EnumUnderlyingType.Int32;

    /// <summary>
    /// The member's number. <see cref="EnumMember.IntegerValue"/> holds it in 64 bits, so for a
    /// <c>ulong</c> enum a number above <see cref="long.MaxValue"/> is negative there; this is
    /// the number the server writes.
    /// </summary>
    public Int128 NumberOf(EnumMember member)
        => UnderlyingType == EnumUnderlyingType.UInt64 ? unchecked((ulong)member.IntegerValue) : member.IntegerValue;

    /// <summary>
    /// Whether two members have names that differ only in case (<c>Mode</c>, <c>mode</c>). Model
    /// binding reads a member name without regard to case and takes the first member that
    /// matches, so it reads <c>mode</c> as <c>Mode</c> (#311, <c>EnumBindingTests</c>). An adapter
    /// sends the number of such an enum in a path, a query, a header and a form.
    /// </summary>
    public bool HasNamesDifferingOnlyInCase()
        => Members.Select(m => m.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() < Members.Count;

    /// <summary>
    /// Whether a double has the number exactly and alone (<c>Number.isSafeInteger</c>): up to
    /// 2^53 - 1 in both directions. Beyond that a double has only some integers, and a client
    /// that holds numbers as doubles neither reads nor writes every one of them.
    /// </summary>
    public static bool IsSafeInteger(Int128 number) => number >= -MaxSafeInteger && number <= MaxSafeInteger;

    /// <summary>
    /// Whether the number is one a double has: every safe integer, and beyond them the
    /// multiples of a power of two (2^60, but not 2^60 + 1). A JSON number that is none is read
    /// as its neighbour.
    /// </summary>
    public static bool IsExactDouble(Int128 number) => (Int128)(double)number == number;

    /// <summary>
    /// The integer JavaScript writes for a number it holds (<c>String</c>,
    /// <c>JSON.stringify</c>): the shortest digits that name the double, 17 at most, and zeros
    /// behind them. For 2^60, which a double has exactly, that is 1152921504606847000.
    /// </summary>
    public static Int128 WrittenByJavaScript(Int128 number)
        => Int128.Parse(
            ((double)number).ToString("R", System.Globalization.CultureInfo.InvariantCulture),
            System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// What a client that holds numbers as doubles loses of an enum the server writes as a
    /// number (#234), in sentences for a warning; null when it loses nothing.
    /// </summary>
    public string? DoublePrecisionLoss()
    {
        static string Text(Int128 number) => number.ToString(System.Globalization.CultureInfo.InvariantCulture);
        static string List(IReadOnlyList<string> names) => names.Count == 1 ? names[0] : string.Join(", ", names.Take(names.Count - 1)) + " and " + names[^1];

        var missing = Members.Where(m => !IsExactDouble(NumberOf(m))).Select(m => $"{m.Name} ({Text(NumberOf(m))})").ToList();
        var rewritten = Members
            .Where(m => NumberOf(m) is var number && IsExactDouble(number) && WrittenByJavaScript(number) != number)
            .Select(m => $"{m.Name} ({Text(NumberOf(m))}) is read exactly, but JavaScript writes it as {Text(WrittenByJavaScript(NumberOf(m)))}, so a value that is sent is another number")
            .ToList();
        var flags = IsFlags && Members.Any(m => !IsSafeInteger(NumberOf(m)));

        var sentences = new List<string>();
        if (missing.Count > 0)
        {
            sentences.Add(
                $"{List(missing)} {(missing.Count == 1 ? "is a number" : "are numbers")} JavaScript does not have: in typescript, vue and react the enum's object leaves "
                + $"{(missing.Count == 1 ? "it" : "them")} out and the enum is typed number, and such a value is read and sent as a neighbouring number.");
        }

        sentences.AddRange(rewritten.Select(r => r + "."));
        if (flags)
            sentences.Add("The enum has [Flags], and a combination of flags beyond 2^53 loses precision.");

        return sentences.Count == 0 ? null : string.Join(" ", sentences);
    }

    private const long MaxSafeInteger = 9007199254740991;
}

/// <summary>The integral types an enum can be declared with.</summary>
public enum EnumUnderlyingType
{
    SByte,
    Byte,
    Int16,
    UInt16,
    Int32,
    UInt32,
    Int64,
    UInt64,
}

/// <summary>A discriminated union (polymorphic hierarchy with a tag property).</summary>
public sealed record UnionType : TypeDefinition
{
    public required DiscriminatorStrategy Discriminator { get; init; }

    public required IReadOnlyList<UnionVariant> Variants { get; init; }
}

/// <summary>
/// A type alias — <c>Target</c> is the underlying type, with optional
/// branded-type semantics for output adapters that support them.
/// </summary>
public sealed record AliasType : TypeDefinition
{
    public required TypeRef Target { get; init; }
}

public enum PrimitiveKind
{
    Boolean,
    String,
    Byte,
    SByte,
    Int16,
    UInt16,
    Int32,
    UInt32,
    Int64,
    UInt64,
    Single,
    Double,
    Decimal,
    Guid,
    Uri,
    DateTime,
    DateTimeOffset,
    DateOnly,
    TimeOnly,
    TimeSpan,
    Bytes,
    Object,
}

public enum RecordSourceKind
{
    Record,
    Class,
    Struct,
}

public sealed record TypeParameter(string Name)
{
    /// <summary>
    /// The parameter stands for value types only (<c>where T : struct</c>). Its <c>T?</c> is a
    /// <c>Nullable&lt;T&gt;</c>, which can be null; without the constraint <c>T?</c> is <c>T</c>
    /// itself where <c>T</c> is a value type (#320, #477).
    /// </summary>
    public bool IsValueType { get; init; }
}

/// <summary>
/// The open-ended part of a record: JSON members that aren't declared fields but sit at the
/// same level (JSON Schema's <c>additionalProperties</c>).
/// </summary>
public sealed record AdditionalProperties
{
    /// <summary>Type of each additional member's value.</summary>
    public required TypeRef ValueType { get; init; }

    /// <summary>Name of the C# member that collects them, e.g. <c>Extensions</c>.</summary>
    public required string MemberName { get; init; }
}

public sealed record EnumMember
{
    public required string Name { get; init; }

    /// <summary>
    /// The member's number, in 64 bits. For an enum whose underlying type is <c>ulong</c> these
    /// are the bits of the unsigned number: read it through <see cref="EnumType.NumberOf"/>.
    /// </summary>
    public long IntegerValue { get; init; }

    /// <summary>
    /// Wire-format name after naming-policy has been applied.
    /// For <see cref="StringEnumWireFormat"/> this is what appears in JSON;
    /// for <see cref="IntegerEnumWireFormat"/> this equals <see cref="Name"/>.
    /// </summary>
    public required string WireName { get; init; }

    /// <summary>
    /// The name from <c>[JsonStringEnumMemberName]</c>, if any. It wins over any naming policy
    /// wherever the member is written as a string (ADR 0023).
    /// </summary>
    public string? ExplicitWireName { get; init; }

    public string? XmlDoc { get; init; }
}

public abstract record EnumWireFormat;

public sealed record IntegerEnumWireFormat : EnumWireFormat;

public sealed record StringEnumWireFormat(NamingConvention Naming) : EnumWireFormat;

public enum NamingConvention
{
    AsWritten,
    CamelCase,
    PascalCase,
    SnakeCase,
    KebabCase,
    ScreamingSnakeCase,

    /// <summary><c>JsonNamingPolicy.KebabCaseUpper</c>: <c>ORDER-ID</c>.</summary>
    ScreamingKebabCase,
}

public sealed record DiscriminatorStrategy
{
    /// <summary>Property name carrying the discriminator, e.g. <c>"$type"</c>.</summary>
    public required string PropertyName { get; init; }

    /// <summary>
    /// Maps a discriminator's text to the variant type id, for the variants that have one
    /// (<see cref="UnionVariant.DiscriminatorKind"/>); a number by its digits.
    /// </summary>
    public required IReadOnlyDictionary<string, TypeId> Mapping { get; init; }

    /// <summary>
    /// What the serializer does with a value of a derived type the base does not list
    /// (<c>JsonPolymorphic.UnknownDerivedTypeHandling</c>). Unless it fails, it writes the base's
    /// own shape, or that of the nearest listed ancestor, so a payload can be the base without a
    /// discriminator (ADR 0010, addendum).
    /// </summary>
    public UnknownDerivedTypeHandling UnknownDerivedTypes { get; init; }

    /// <summary>
    /// The serializer reads a discriminator the base does not list as the base itself
    /// (<c>JsonPolymorphic.IgnoreUnrecognizedTypeDiscriminators</c>), where it fails otherwise.
    /// </summary>
    public bool IgnoresUnrecognizedDiscriminators { get; init; }
}

/// <summary><c>System.Text.Json.Serialization.JsonUnknownDerivedTypeHandling</c>.</summary>
public enum UnknownDerivedTypeHandling
{
    /// <summary>Writing a value of a type the base does not list fails.</summary>
    FailSerialization,

    /// <summary>It is written as the base, without a discriminator.</summary>
    FallBackToBaseType,

    /// <summary>It is written as its nearest listed ancestor, or as the base where it has none.</summary>
    FallBackToNearestAncestor,
}

public sealed record UnionVariant
{
    public required TypeId Target { get; init; }

    /// <summary>
    /// The variant's discriminator as text: the string, or the digits of an integer
    /// (<see cref="DiscriminatorKind"/>); empty for a variant without one.
    /// </summary>
    public required string Discriminator { get; init; }

    /// <summary>
    /// What the discriminator is on the wire (ADR 0042): a JSON string (<c>"$type":"cat"</c>), a
    /// JSON number (<c>"$type":1</c>), or nothing: a variant listed without a discriminator is
    /// written with its own fields and no discriminator, and read as the base.
    /// </summary>
    public DiscriminatorKind DiscriminatorKind { get; init; }
}

/// <summary>What a variant's discriminator is on the wire (<c>[JsonDerivedType]</c>'s second argument).</summary>
public enum DiscriminatorKind
{
    /// <summary><c>[JsonDerivedType(typeof(Cat), "cat")]</c>: a JSON string.</summary>
    String,

    /// <summary><c>[JsonDerivedType(typeof(Cat), 1)]</c>: a JSON number.</summary>
    Integer,

    /// <summary><c>[JsonDerivedType(typeof(Cat))]</c>: none. The value is written without one and read as the base.</summary>
    None,
}
