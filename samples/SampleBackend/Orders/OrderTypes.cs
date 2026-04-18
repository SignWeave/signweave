using SampleBackend.Common;

namespace SampleBackend.Orders;

public enum OrderStatus
{
    Placed,
    Accepted,
    Preparing,
    OutForDelivery,
    Delivered,
    Cancelled,
}

public sealed record OrderItem(Guid MenuItemId, string NameSnapshot, int Quantity, int UnitPriceCents);

/// <summary>A customer order through its lifecycle.</summary>
public sealed record Order(
    Guid Id,
    Guid RestaurantId,
    IReadOnlyList<OrderItem> Items,
    Address DeliveryAddress,
    PaymentMethod Payment,
    OrderStatus Status,
    DateTimeOffset PlacedAt,
    DateTimeOffset? DeliveredAt,
    int TotalCents);
