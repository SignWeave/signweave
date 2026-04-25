using System.Collections.Concurrent;

namespace SampleAuthBackend.Notifications;

public sealed class InMemoryNotificationStore : INotificationStore
{
    private readonly ConcurrentDictionary<string, List<Notification>> _byUser = new();

    public IReadOnlyList<Notification> ListFor(string username)
        => _byUser.TryGetValue(username, out var list) ? list.ToArray() : Array.Empty<Notification>();

    public void Add(string username, Notification notification)
        => _byUser.AddOrUpdate(username,
            _ => new List<Notification> { notification },
            (_, list) => { lock (list) { list.Add(notification); } return list; });
}
