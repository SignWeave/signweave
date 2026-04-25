using SampleBackend.Orders;

namespace SampleBackend.Tracking;

public sealed class OrderTrackingQuery : IOrderTrackingQuery
{
    private readonly IOrderStore _orders;
    private readonly OrderLifecycleSimulator _simulator;

    public OrderTrackingQuery(IOrderStore orders, OrderLifecycleSimulator simulator)
    {
        _orders = orders;
        _simulator = simulator;
    }

    public async System.Threading.Tasks.Task<OrderTrackingSnapshot?> GetSnapshotAsync(
        System.Guid orderId,
        System.Threading.CancellationToken ct = default)
    {
        var order = await _orders.GetAsync(orderId, ct).ConfigureAwait(false);
        if (order is null)
            return null;

        var (eta, driver) = _simulator.GetCurrentTrackingFor(orderId);

        return new OrderTrackingSnapshot(
            order.Id,
            order.Status,
            order.PlacedAt,
            eta,
            driver);
    }
}
