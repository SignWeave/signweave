namespace SampleAuthBackend.Notifications;

public interface INotificationStore
{
    IReadOnlyList<Notification> ListFor(string username);
    void Add(string username, Notification notification);
}
