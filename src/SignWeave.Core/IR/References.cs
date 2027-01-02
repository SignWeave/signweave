namespace SignWeave.Core.IR;

/// <summary>
/// Reference to a type at a use-site (field, parameter, return).
/// Does not say whether it may itself be null — that lives on <see cref="FieldShape"/>,
/// <see cref="HubParameter"/>, <see cref="RestParameter"/>, and siblings, and for what it is made
/// of (elements, map values, type arguments) on the reference around it.
/// </summary>
public abstract record TypeRef;

/// <summary>Reference to a named type, with optional generic type arguments.</summary>
public sealed record NamedTypeRef : TypeRef
{
    public required TypeId Target { get; init; }

    public IReadOnlyList<TypeRef> TypeArguments { get; init; } = [];

    /// <summary>
    /// The positions of the <see cref="TypeArguments"/> that may be null (<c>Box&lt;int?&gt;</c>,
    /// <c>Box&lt;string?&gt;</c>), in ascending order (#320). Empty where none may.
    /// </summary>
    public IReadOnlyList<int> NullableArguments { get; init; } = [];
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
/// <para>
/// A field also says in which shape of its record it is (ADR 0033):
/// <see cref="IsReadByServer"/> puts it into the request shape, <see cref="IsWrittenByServer"/>
/// into the response shape, where <see cref="MayBeOmittedByServer"/> makes it optional. All
/// three are independent of the two flags above.
/// </para>
/// </summary>
public sealed record FieldShape
{
    public required string Name { get; init; }

    public required TypeRef Type { get; init; }

    /// <summary>True if the wire value may be null.</summary>
    public bool IsNullable { get; init; }

    /// <summary>
    /// True if the JSON key must be present in a payload the server reads. It is a statement
    /// about the request shape.
    /// </summary>
    public bool IsRequired { get; init; }

    /// <summary>
    /// True if the backend itself says that a request needs the key: the <c>required</c>
    /// modifier, <c>[Required]</c> or <c>[JsonRequired]</c>. The server then refuses a payload
    /// without it. It implies <see cref="IsRequired"/>, which is also true where nothing says
    /// otherwise and the member has no default (a value type, a parameter of a record); such a
    /// key the server does not insist on, and the request shape does not demand it where the
    /// response shape may lack it (ADR 0033).
    /// </summary>
    public bool IsExplicitlyRequired { get; init; }

    /// <summary>
    /// True if the server reads the field from a payload it receives: the serializer when it
    /// reads JSON, or model binding when the record is a query object. False for a property the
    /// server only computes or only writes, such as a getter-only one; such a field is not part
    /// of the record's request shape (ADR 0033).
    /// </summary>
    public bool IsReadByServer { get; init; } = true;

    /// <summary>
    /// True if the server writes the field into a payload it sends. False for a property it only
    /// reads; such a field is not part of the record's response shape (ADR 0033).
    /// </summary>
    public bool IsWrittenByServer { get; init; } = true;

    /// <summary>
    /// True if the server may leave the key out of a payload it sends, because an ignore
    /// condition of the serializer applies to the field: the field is optional in the record's
    /// response shape (ADR 0033). False for a field the server always writes, whatever its
    /// value. It is to the response shape what <see cref="IsRequired"/> is to the request shape,
    /// and as independent of <see cref="IsNullable"/>.
    /// </summary>
    public bool MayBeOmittedByServer { get; init; }

    /// <summary>
    /// True if the server may leave the key out of a payload it sends whatever the value is
    /// (#352): a writer of the framework drops the member, as MVC's problem writer drops the
    /// members of a <c>ProblemDetails</c> subclass under <c>AddProblemDetails()</c>. Set together
    /// with <see cref="MayBeOmittedByServer"/>, which makes the key optional in the response shape.
    /// Where an ignore condition leaves a key out, the missing key stands for the default; here it
    /// stands for nothing, so a target that has no absent value (.NET) types the member nullable.
    /// Independent of <see cref="IsNullable"/>: the wire value is never null.
    /// </summary>
    public bool MayBeDroppedByServer { get; init; }

    /// <summary>
    /// True if only the serializer reads and writes the field, and model binding never sets it:
    /// a field of the class, or a property that is not public, put on the wire by
    /// <c>[JsonInclude]</c> or <c>IncludeFields</c> (ADR 0042). A query object or a form object
    /// of the record never sends it, even where a JSON body of the same record does.
    /// </summary>
    public bool IsSerializerOnly { get; init; }

    /// <summary>
    /// True if the request shape has the field as text, whatever <see cref="Type"/> says (#315):
    /// <see cref="TypeShapes.TextOf"/> of it, a <c>string</c> for each record in it. Model binding
    /// reads the member, or each element, key or value of it, from one text that the backend's
    /// own code parses (<c>TryParse</c>, <c>IParsable&lt;T&gt;</c>, a type converter), and the
    /// record is only ever bound from a query or a form, never read from JSON. So the caller
    /// passes that text. The response shape keeps <see cref="Type"/>; where the record is never
    /// received, <see cref="Type"/> is the text type as well.
    /// </summary>
    public bool IsSentAsText { get; init; }

    /// <summary>
    /// True for a field that the request shape has only since #315, and that earlier versions of
    /// the generated client did not have: a field with <see cref="IsSentAsText"/>, or an object
    /// whose request shape has only such fields. Such a field is optional. A target whose types
    /// take their fields as positional parameters keeps it out of them, so that code written
    /// against an earlier version still compiles: no new parameter, and none moved. False where
    /// the server demands the field; a request without it always failed.
    /// </summary>
    public bool IsAddedForText { get; init; }

    /// <summary>
    /// The constant the source gives the member where a payload has no key for it: the default
    /// of a positional record's parameter (<c>int Page = 1</c>) or a property's initializer that
    /// is a constant (<c>= 20</c>, <c>= ""</c>). Null where there is none, where it is
    /// <c>null</c> or <c>default</c>, and where it is no constant (<c>= []</c>,
    /// <c>= DateTime.UtcNow</c>, a value the constructor sets).
    /// </summary>
    public object? DefaultValue { get; init; }

    public string? XmlDoc { get; init; }

    /// <summary>Override for the on-wire property name (from <c>[JsonPropertyName]</c>).</summary>
    public string? WireName { get; init; }

    /// <summary>
    /// The member's name in a client that has names of its own for its members, from a
    /// <c>[ClientRename]</c> on the property (#56); null where the member keeps
    /// <see cref="Name"/>. It never changes the wire name: an adapter that applies it says the
    /// wire name explicitly. An adapter whose types mirror the wire (the TypeScript family) has
    /// no member name apart from the wire name; the extractor sets none for such a target.
    /// </summary>
    public string? ClientName { get; init; }

    /// <summary>
    /// The enum wire format at this use site when a property-level <c>[JsonConverter]</c> sets one,
    /// which beats both the options and the enum's own format (ADR 0023); null otherwise.
    /// A property-level string converter always writes member names as written.
    /// </summary>
    public EnumWireFormat? EnumWireFormat { get; init; }

    /// <summary>
    /// How the server writes the numbers in this field's value: the number itself, its element,
    /// its dictionary value, a type argument (ADR 0042). It comes from <c>[JsonNumberHandling]</c>
    /// on the property, else on the record that declares it (the attribute is not inherited),
    /// else from the options. The default,
    /// <see cref="NumberWireFormat.Number"/>, is a plain JSON number. Set only where the field's
    /// type holds a number.
    /// </summary>
    public NumberWireFormat NumberFormat { get; init; }

    public required FilterMetadata Filter { get; init; }
}
