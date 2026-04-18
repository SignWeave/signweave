using SampleBackend.Orders;

namespace SampleBackend.Tracking;

/// <summary>Server-to-client events pushed by the order tracking hub.</summary>
public interface IOrderTrackingClient
{
    Task OrderStatusChanged(string orderId, OrderStatus newStatus, DateTimeOffset at);
    Task DriverLocationUpdated(string orderId, DriverLocation location);
    Task OrderCancelled(string orderId, string reason, DateTimeOffset at);
}
