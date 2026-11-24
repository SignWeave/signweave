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

    public required FilterMetadata Filter { get; init; }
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

public sealed record TypeParameter(string Name);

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

    /// <summary>Integer value for integer-wire enums.</summary>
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

    /// <summary>Maps wire discriminator string to the variant type id.</summary>
    public required IReadOnlyDictionary<string, TypeId> Mapping { get; init; }
}

public sealed record UnionVariant
{
    public required TypeId Target { get; init; }

    public required string Discriminator { get; init; }
}
