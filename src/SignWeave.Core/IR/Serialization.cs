namespace SignWeave.Core.IR;

/// <summary>
/// JSON-serialization conventions used by the source ASP.NET project.
/// REST and SignalR can be configured independently; both are modeled.
/// </summary>
public sealed record SerializationContext
{
    public required JsonContext Rest { get; init; }

    public required JsonContext SignalR { get; init; }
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

    public bool IgnoreNullValues { get; init; }

    public bool IgnoreReadOnlyProperties { get; init; }

    public bool StringEnumsEnabled { get; init; }
}
