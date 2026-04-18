namespace SampleBackend.Orders;

public static class OrderTransitions
{
    public static OrderStatus? Next(OrderStatus current) => current switch
    {
        OrderStatus.Placed => OrderStatus.Accepted,
        OrderStatus.Accepted => OrderStatus.Preparing,
        OrderStatus.Preparing => OrderStatus.OutForDelivery,
        OrderStatus.OutForDelivery => OrderStatus.Delivered,
        _ => null,
    };

    public static bool CanCancel(OrderStatus current) => current is
        OrderStatus.Placed or OrderStatus.Accepted or OrderStatus.Preparing;
}
