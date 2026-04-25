namespace SampleBackend.Tracking;

public interface IOrderTrackingQuery
{
    System.Threading.Tasks.Task<OrderTrackingSnapshot?> GetSnapshotAsync(
        System.Guid orderId,
        System.Threading.CancellationToken ct = default);
}
