using Microsoft.AspNetCore.SignalR;

namespace SampleAuthBackend.Notifications;

public sealed class NotificationPublisher : BackgroundService
{
    private readonly INotificationStore _store;
    private readonly IHubContext<NotificationsHub, INotificationsClient> _hub;

    public NotificationPublisher(INotificationStore store, IHubContext<NotificationsHub, INotificationsClient> hub)
    {
        _store = store;
        _hub = hub;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var counter = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            counter++;
            var notification = new Notification(
                Guid.NewGuid(),
                $"Notification #{counter}",
                $"Server-pushed at {DateTimeOffset.UtcNow:HH:mm:ss}",
                DateTimeOffset.UtcNow);

            // Persist + push for "demo" user (we don't track logged-in users centrally for this sample).
            const string demoUser = "demo";
            _store.Add(demoUser, notification);
            await _hub.Clients.Group(NotificationsHub.GroupName(demoUser))
                .NotificationReceived(notification)
                .ConfigureAwait(false);
        }
    }
}
