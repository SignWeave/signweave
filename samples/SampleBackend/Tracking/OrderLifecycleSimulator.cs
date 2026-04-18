using System.Threading.Channels;
using Microsoft.AspNetCore.SignalR;
using SampleBackend.Orders;

namespace SampleBackend.Tracking;

public sealed class OrderLifecycleSimulator : BackgroundService, IOrderLifecycleScheduler
{
    private static readonly TimeSpan StepDelay = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan DriverPingInterval = TimeSpan.FromSeconds(2);
    private const int DriverPingCount = 3;

    private readonly Channel<Guid> _incoming = Channel.CreateUnbounded<Guid>();
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IHubContext<OrderTrackingHub, IOrderTrackingClient> _hub;
    private readonly TimeProvider _clock;
    private readonly ILogger<OrderLifecycleSimulator> _log;

    public OrderLifecycleSimulator(
        IServiceScopeFactory scopeFactory,
        IHubContext<OrderTrackingHub, IOrderTrackingClient> hub,
        TimeProvider clock,
        ILogger<OrderLifecycleSimulator> log)
    {
        _scopeFactory = scopeFactory;
        _hub = hub;
        _clock = clock;
        _log = log;
    }

    public void Track(Guid orderId) => _incoming.Writer.TryWrite(orderId);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var orderId in _incoming.Reader.ReadAllAsync(stoppingToken))
        {
            _ = Task.Run(() => RunOneAsync(orderId, stoppingToken), stoppingToken);
        }
    }

    private async Task RunOneAsync(Guid orderId, CancellationToken ct)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var store = scope.ServiceProvider.GetRequiredService<IOrderStore>();

            var order = await store.GetAsync(orderId, ct);
            if (order is null)
                return;

            while (!ct.IsCancellationRequested)
            {
                var next = OrderTransitions.Next(order.Status);
                if (next is null)
                    return;

                if (order.Status == OrderStatus.OutForDelivery)
                    await SendDriverPingsAsync(orderId, ct);
                else
                    await Task.Delay(StepDelay, _clock, ct);

                var updated = await store.UpdateStatusAsync(orderId, next.Value, ct);
                if (updated is null)
                    return;
                order = updated;

                await _hub.Clients
                    .Group(OrderTrackingHub.GroupName(orderId.ToString()))
                    .OrderStatusChanged(orderId.ToString(), order.Status, _clock.GetUtcNow());
            }
        }
        catch (OperationCanceledException)
        {
            // host shutting down — fine
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Order lifecycle simulator failed for {OrderId}.", orderId);
        }
    }

    private async Task SendDriverPingsAsync(Guid orderId, CancellationToken ct)
    {
        var rng = new Random(orderId.GetHashCode());
        var groupName = OrderTrackingHub.GroupName(orderId.ToString());

        for (var i = 0; i < DriverPingCount; i++)
        {
            await Task.Delay(DriverPingInterval, _clock, ct);
            var location = new DriverLocation(
                Lat: 52.5 + rng.NextDouble() * 0.05,
                Lng: 13.4 + rng.NextDouble() * 0.05,
                RecordedAt: _clock.GetUtcNow());
            await _hub.Clients.Group(groupName).DriverLocationUpdated(orderId.ToString(), location);
        }
    }
}
