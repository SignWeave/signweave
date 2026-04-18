using SampleBackend.Tracking;

namespace SampleBackend.Tests.Tracking;

internal sealed class NoOpLifecycleScheduler : IOrderLifecycleScheduler
{
    public void Track(Guid orderId)
    {
        // intentionally empty
    }
}
