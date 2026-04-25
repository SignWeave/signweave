namespace SampleAuthBackend.Notifications;

public interface INotificationsClient
{
    Task NotificationReceived(Notification notification);
}
