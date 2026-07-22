using Microsoft.AspNetCore.SignalR;

namespace SampleBackend.Tracking;

public sealed class OrderTrackingHub : Hub<IOrderTrackingClient>
{
    private readonly IOrderTrackingQuery _query;

    public OrderTrackingHub(IOrderTrackingQuery query) => _query = query;

    public Task SubscribeToOrder(string orderId)
        => Groups.AddToGroupAsync(Context.ConnectionId, GroupName(orderId));

    public Task UnsubscribeFromOrder(string orderId)
        => Groups.RemoveFromGroupAsync(Context.ConnectionId, GroupName(orderId));

    // Unary (request/response) hub method: it must NOT declare a CancellationToken parameter —
    // SignalR does not inject one for non-streaming methods and would count it as a wire argument,
    // making the method uncallable. The correct cancellation source is Context.ConnectionAborted.
    public async Task<OrderTrackingSnapshot> GetSnapshot(string orderId)
    {
        var snap = await _query.GetSnapshotAsync(System.Guid.Parse(orderId), Context.ConnectionAborted).ConfigureAwait(false);
        return snap ?? throw new HubException($"Order '{orderId}' not found.");
    }

    internal static string GroupName(string orderId) => $"order:{orderId}";
}
