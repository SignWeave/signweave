using SampleBackend.Common;

namespace SampleBackend.Orders;

public sealed record OrderItemDraft(Guid MenuItemId, int Quantity);

public sealed record PlaceOrderRequest(
    Guid RestaurantId,
    IReadOnlyList<OrderItemDraft> Items,
    Address DeliveryAddress,
    PaymentMethod Payment);

public sealed record CancelOrderRequest(string Reason);
