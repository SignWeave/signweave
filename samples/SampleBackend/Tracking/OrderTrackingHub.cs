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

    public async Task<OrderTrackingSnapshot> GetSnapshot(string orderId, CancellationToken ct)
    {
        var snap = await _query.GetSnapshotAsync(System.Guid.Parse(orderId), ct).ConfigureAwait(false);
        return snap ?? throw new HubException($"Order '{orderId}' not found.");
    }

    internal static string GroupName(string orderId) => $"order:{orderId}";
}
