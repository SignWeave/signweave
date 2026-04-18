using SampleBackend.Common;

namespace SampleBackend.Orders;

public sealed class OrderValidationException(string message) : Exception(message);

public interface IOrderStore
{
    Task<Order> PlaceAsync(PlaceOrderRequest request, CancellationToken ct);
    Task<Order?> GetAsync(Guid id, CancellationToken ct);
    Task<Page<Order>> ListAsync(int pageSize, string? cursor, CancellationToken ct);
    Task<Order?> UpdateStatusAsync(Guid id, OrderStatus newStatus, CancellationToken ct);
}
