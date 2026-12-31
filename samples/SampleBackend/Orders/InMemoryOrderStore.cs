using System.Collections.Concurrent;
using SampleBackend.Common;
using SampleBackend.Restaurants;

namespace SampleBackend.Orders;

public sealed class InMemoryOrderStore : IOrderStore
{
    private readonly IRestaurantStore _restaurants;
    private readonly TimeProvider _clock;
    private readonly ConcurrentDictionary<Guid, Order> _orders = new();

    public InMemoryOrderStore(IRestaurantStore restaurants, TimeProvider clock)
    {
        _restaurants = restaurants;
        _clock = clock;
    }

    public async Task<Order> PlaceAsync(PlaceOrderRequest request, CancellationToken ct)
    {
        var restaurant = await _restaurants.GetAsync(request.RestaurantId, ct)
            ?? throw new OrderValidationException($"Restaurant {request.RestaurantId} not found.");

        if (request.Items.Count == 0)
            throw new OrderValidationException("Order must contain at least one item.");

        var menuById = restaurant.MenuItems.ToDictionary(m => m.Id);
        var lineItems = new List<OrderItem>(request.Items.Count);
        var total = 0;

        foreach (var draft in request.Items)
        {
            if (!menuById.TryGetValue(draft.MenuItemId, out var menuItem))
                throw new OrderValidationException($"Menu item {draft.MenuItemId} not on this restaurant's menu.");

            if (!menuItem.IsAvailable)
                throw new OrderValidationException($"Menu item '{menuItem.Name}' is not currently available.");

            if (draft.Quantity <= 0)
                throw new OrderValidationException("Quantity must be positive.");

            lineItems.Add(new OrderItem(menuItem.Id, menuItem.Name, draft.Quantity, menuItem.PriceCents));
            total += draft.Quantity * menuItem.PriceCents;
        }

        var order = new Order(
            Id: Guid.NewGuid(),
            RestaurantId: restaurant.Id,
            Items: lineItems,
            DeliveryAddress: request.DeliveryAddress,
            Payment: request.Payment,
            Status: OrderStatus.Placed,
            PlacedAt: _clock.GetUtcNow(),
            DeliveredAt: null,
            TotalCents: total);

        _orders[order.Id] = order;
        return order;
    }

    public Task<Order?> GetAsync(Guid id, CancellationToken ct)
        => Task.FromResult(_orders.TryGetValue(id, out var o) ? o : null);

    public Task<Page<Order>> ListAsync(int pageSize, string? cursor, CancellationToken ct)
    {
        var ordered = _orders.Values
            .OrderByDescending(o => o.PlacedAt)
            .ThenBy(o => o.Id)
            .ToList();

        var start = string.IsNullOrEmpty(cursor) ? 0 : int.Parse(cursor);
        var slice = ordered.Skip(start).Take(pageSize).ToList();
        var nextIndex = start + slice.Count;
        var nextCursor = nextIndex < ordered.Count ? nextIndex.ToString() : null;
        return Task.FromResult(new Page<Order>(slice, nextCursor));
    }

    public Task<Order?> UpdateStatusAsync(Guid id, OrderStatus newStatus, CancellationToken ct)
    {
        while (_orders.TryGetValue(id, out var current))
        {
            // A cancelled order stays cancelled, whatever step the simulator had planned for it.
            if (current.Status == OrderStatus.Cancelled && newStatus != OrderStatus.Cancelled)
                return Task.FromResult<Order?>(null);

            var deliveredAt = newStatus == OrderStatus.Delivered ? _clock.GetUtcNow() : current.DeliveredAt;
            var updated = current with { Status = newStatus, DeliveredAt = deliveredAt };
            if (_orders.TryUpdate(id, updated, current))
                return Task.FromResult<Order?>(updated);
            // lost the race — re-read and retry
        }
        return Task.FromResult<Order?>(null);
    }
}
