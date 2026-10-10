namespace SignWeave.Core.IR;

/// <summary>
/// Reference to a type at a use-site (field, parameter, return).
/// Does not carry nullability — nullability lives on <see cref="FieldShape"/>,
/// <see cref="HubParameter"/>, <see cref="RestParameter"/>, and siblings.
/// </summary>
public abstract record TypeRef;

/// <summary>Reference to a named type, with optional generic type arguments.</summary>
public sealed record NamedTypeRef : TypeRef
{
    public required TypeId Target { get; init; }

    public IReadOnlyList<TypeRef> TypeArguments { get; init; } = [];
}

/// <summary>Reference to a primitive type.</summary>
public sealed record PrimitiveRef(PrimitiveKind Kind) : TypeRef;

/// <summary>
/// A binary body: a file the server answers with, or a file a form uploads (ADR 0026). It stands
/// only in body positions (response arms, form file fields), never for a DTO property. A
/// <c>byte[]</c> is not binary: System.Text.Json writes it as a base64 string.
/// </summary>
public sealed record BinaryRef : TypeRef;

/// <summary>
/// Reference to a generic type parameter from the enclosing declaration
/// (e.g. <c>T</c> inside <c>Page&lt;T&gt;</c>).
/// </summary>
public sealed record TypeParameterRef(string Name) : TypeRef;

/// <summary>Reference to a fixed-length array <c>T[]</c>.</summary>
public sealed record ArrayTypeRef : TypeRef
{
    public required TypeRef Element { get; init; }

    public bool ElementNullable { get; init; }
}

/// <summary>
/// Reference to a list-like collection (<see cref="List{T}"/>,
/// <c>IReadOnlyList&lt;T&gt;</c>, <c>ICollection&lt;T&gt;</c>,
/// <see cref="HashSet{T}"/>, ...).
/// </summary>
public sealed record ListTypeRef : TypeRef
{
    public required TypeRef Element { get; init; }

    public bool ElementNullable { get; init; }

    public required CollectionShape Shape { get; init; }
}

/// <summary>
/// Reference to a map/dictionary (<see cref="Dictionary{TKey, TValue}"/>,
/// <c>IReadOnlyDictionary&lt;K, V&gt;</c>, ...).
/// </summary>
public sealed record MapTypeRef : TypeRef
{
    public required TypeRef Key { get; init; }

    public required TypeRef Value { get; init; }

    public bool ValueNullable { get; init; }
}

/// <summary>
/// Shape hint for how a collection was declared on the source side.
/// Adapters may use this to pick the closest target-language equivalent
/// (readonly vs mutable, ordered vs set).
/// </summary>
public enum CollectionShape
{
    List,           // List<T>, IList<T>
    ReadOnlyList,   // IReadOnlyList<T>, IReadOnlyCollection<T>
    Set,            // HashSet<T>, ISet<T>, IReadOnlySet<T>
    Enumerable,     // IEnumerable<T>, ICollection<T>, IAsyncEnumerable<T> without stronger hint
}

/// <summary>
/// A field on a record. Nullability and optionality are two orthogonal flags:
/// <see cref="IsNullable"/> asks "can the wire value be null?", while
/// <see cref="IsRequired"/> asks "must the JSON key be present?". Both
/// combinations are valid and express different contracts.
/// </summary>
public sealed record FieldShape
{
    public required string Name { get; init; }

    public required TypeRef Type { get; init; }

    /// <summary>True if the wire value may be null.</summary>
    public bool IsNullable { get; init; }

    /// <summary>True if the JSON key must be present in a payload.</summary>
    public bool IsRequired { get; init; }

    /// <summary>Default value (if any) — only meaningful when !IsRequired.</summary>
    public object? DefaultValue { get; init; }

    public string? XmlDoc { get; init; }

    /// <summary>Override for the on-wire property name (from <c>[JsonPropertyName]</c>).</summary>
    public string? WireName { get; init; }

    /// <summary>
    /// The enum wire format at this use site when a property-level <c>[JsonConverter]</c> sets one,
    /// which beats both the options and the enum's own format (ADR 0023); null otherwise.
    /// A property-level string converter always writes member names as written.
    /// </summary>
    public EnumWireFormat? EnumWireFormat { get; init; }

    public required FilterMetadata Filter { get; init; }
}
