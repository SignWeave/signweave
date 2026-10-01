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

    public required FilterMetadata Filter { get; init; }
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
