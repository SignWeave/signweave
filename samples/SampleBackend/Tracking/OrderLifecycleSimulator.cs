using System.Collections.Concurrent;
using System.Threading.Channels;
using Microsoft.AspNetCore.SignalR;
using SampleBackend.Orders;

namespace SampleBackend.Tracking;

public sealed class OrderLifecycleSimulator : BackgroundService, IOrderLifecycleScheduler
{
    private static readonly TimeSpan DriverPingInterval = TimeSpan.FromSeconds(2);
    private const int DriverPingCount = 3;
    private static readonly TimeSpan EstimatedDeliveryWindow = TimeSpan.FromMinutes(5);

    private readonly Channel<Guid> _incoming = Channel.CreateUnbounded<Guid>();
    private readonly ConcurrentDictionary<Guid, DriverPosition> _driverPositions = new();
    private readonly ConcurrentDictionary<Guid, DateTimeOffset> _etas = new();
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IHubContext<OrderTrackingHub, IOrderTrackingClient> _hub;
    private readonly TimeProvider _clock;
    private readonly ILogger<OrderLifecycleSimulator> _log;
    private readonly TimeSpan _stepDelay;

    public OrderLifecycleSimulator(
        IServiceScopeFactory scopeFactory,
        IHubContext<OrderTrackingHub, IOrderTrackingClient> hub,
        TimeProvider clock,
        ILogger<OrderLifecycleSimulator> log,
        IConfiguration configuration)
    {
        _scopeFactory = scopeFactory;
        _hub = hub;
        _clock = clock;
        _log = log;
        _stepDelay = configuration.GetValue("OrderLifecycle:StepDelay", TimeSpan.FromSeconds(4));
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
                {
                    _etas[orderId] = _clock.GetUtcNow() + EstimatedDeliveryWindow;
                    await SendDriverPingsAsync(orderId, ct);
                }
                else
                    await Task.Delay(_stepDelay, _clock, ct);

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
            var capturedAt = _clock.GetUtcNow();
            var lat = 52.5 + rng.NextDouble() * 0.05;
            var lng = 13.4 + rng.NextDouble() * 0.05;
            var heading = rng.NextDouble() * 360.0;
            var speed = 10.0 + rng.NextDouble() * 30.0;

            var location = new DriverLocation(lat, lng, capturedAt);
            _driverPositions[orderId] = new DriverPosition(lat, lng, heading, speed, capturedAt);

            await _hub.Clients.Group(groupName).DriverLocationUpdated(orderId.ToString(), location);
        }
    }

    public (DateTimeOffset? EstimatedDelivery, DriverPosition? Driver) GetCurrentTrackingFor(Guid orderId)
    {
        var eta = _etas.TryGetValue(orderId, out var etaValue) ? etaValue : (DateTimeOffset?)null;
        var driver = _driverPositions.TryGetValue(orderId, out var dp) ? dp : null;
        return (eta, driver);
    }
}
