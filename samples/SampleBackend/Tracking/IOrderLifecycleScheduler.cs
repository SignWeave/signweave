namespace SampleBackend.Tracking;

/// <summary>
/// Surface that the order controller calls when a new order is placed,
/// asking the simulator to start advancing its lifecycle.
/// </summary>
public interface IOrderLifecycleScheduler
{
    void Track(Guid orderId);
}
