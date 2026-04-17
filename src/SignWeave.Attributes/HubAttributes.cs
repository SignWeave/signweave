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
/// a typed receiver interface. Apply to the hub class.
/// </summary>
/// <remarks>
/// Use this when you can't refactor to <see cref="HubReceiverAttribute"/> or
/// <c>Hub&lt;TClient&gt;</c> — for example, when migrating an existing codebase
/// gradually. Each declared event becomes a typed receiver method in the generated
/// client.
/// </remarks>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = true)]
public sealed class HubSendEventAttribute : Attribute
{
    public HubSendEventAttribute(string eventName, Type payloadType)
    {
        EventName = eventName;
        PayloadType = payloadType;
    }

    public string EventName { get; }

    public Type PayloadType { get; }
}
