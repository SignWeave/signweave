namespace SignWeave;

/// <summary>
/// Declares a receiver interface for a SignalR hub that does not use the
/// <c>Hub&lt;TClient&gt;</c> strongly-typed pattern. Apply to the hub class
/// to tell SignWeave which interface defines the server-to-client events.
/// </summary>
/// <remarks>
/// Prefer <c>Hub&lt;TClient&gt;</c> when possible. This attribute is a
/// compatibility escape hatch for projects that use plain <c>Hub</c> and
/// dynamic <c>Clients.All.SendAsync("EventName", ...)</c> calls.
/// </remarks>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = true)]
public sealed class HubReceiverAttribute : Attribute
{
    public HubReceiverAttribute(Type receiverInterface)
    {
        ReceiverInterface = receiverInterface;
    }

    public Type ReceiverInterface { get; }
}

/// <summary>
/// Declares an outgoing server-to-client event that is invoked dynamically
/// (via <c>Clients.*.SendAsync("EventName", payload)</c>) rather than through
/// a typed receiver interface. Apply to the hub class, once per event.
/// </summary>
/// <remarks>
/// Use this when you can't refactor to <see cref="HubReceiverAttribute"/> or
/// <c>Hub&lt;TClient&gt;</c> — for example, when migrating an existing codebase
/// gradually. Each declared event becomes a typed subscription in the generated
/// client, with one parameter per argument type, in the order of the arguments
/// <c>SendAsync</c> passes. The event name is the one <c>SendAsync</c> sends.
/// Nothing checks the declaration against the hub's calls: an event the hub sends
/// and no attribute declares is not in the client.
/// </remarks>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = true)]
public sealed class HubSendEventAttribute : Attribute
{
    /// <summary>An event without arguments.</summary>
    /// <param name="eventName">The name the hub sends the event under.</param>
    public HubSendEventAttribute(string eventName)
    {
        EventName = eventName;
        PayloadType = typeof(void);
        ArgumentTypes = Array.Empty<Type>();
    }

    /// <summary>An event with one argument; <c>null</c> or <c>typeof(void)</c> for none.</summary>
    /// <param name="eventName">The name the hub sends the event under.</param>
    /// <param name="payloadType">The type of the argument.</param>
    public HubSendEventAttribute(string eventName, Type payloadType)
    {
        EventName = eventName;
        PayloadType = payloadType;
        ArgumentTypes = payloadType is null || payloadType == typeof(void) ? Array.Empty<Type>() : new[] { payloadType };
    }

    /// <summary>An event with two or more arguments.</summary>
    /// <param name="eventName">The name the hub sends the event under.</param>
    /// <param name="firstType">The type of the first argument.</param>
    /// <param name="secondType">The type of the second argument.</param>
    /// <param name="moreTypes">The types of the arguments after them, in their order.</param>
    /// <remarks>
    /// Two fixed types in front of the <c>params</c> keep <c>[HubSendEvent("x", null)]</c> bound
    /// to the constructor with one type, as it was before this one existed.
    /// </remarks>
    public HubSendEventAttribute(string eventName, Type firstType, Type secondType, params Type[] moreTypes)
    {
        EventName = eventName;
        PayloadType = firstType;
        var types = new List<Type> { firstType, secondType };
        types.AddRange(moreTypes ?? Array.Empty<Type>());
        ArgumentTypes = types;
    }

    public string EventName { get; }

    /// <summary>The type of the first argument; <c>typeof(void)</c> (or <c>null</c>, as given) for an event without one.</summary>
    public Type PayloadType { get; }

    /// <summary>The types of the event's arguments, in their order.</summary>
    public IReadOnlyList<Type> ArgumentTypes { get; }
}
