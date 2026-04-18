using Microsoft.AspNetCore.SignalR;

namespace SampleBackend.Tracking;

public sealed class OrderTrackingHub : Hub<IOrderTrackingClient>
{
    public Task SubscribeToOrder(string orderId)
        => Groups.AddToGroupAsync(Context.ConnectionId, GroupName(orderId));

    public Task UnsubscribeFromOrder(string orderId)
        => Groups.RemoveFromGroupAsync(Context.ConnectionId, GroupName(orderId));

    internal static string GroupName(string orderId) => $"order:{orderId}";
}
