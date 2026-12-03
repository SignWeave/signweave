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
