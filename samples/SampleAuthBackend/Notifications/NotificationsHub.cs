using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace SampleAuthBackend.Notifications;

[Authorize]
public sealed class NotificationsHub : Hub<INotificationsClient>
{
    private readonly INotificationStore _store;

    public NotificationsHub(INotificationStore store) => _store = store;

    public override async Task OnConnectedAsync()
    {
        // Group user by username so we can target them later.
        var username = Context.User?.Identity?.Name;
        if (!string.IsNullOrEmpty(username))
            await Groups.AddToGroupAsync(Context.ConnectionId, GroupName(username));
        await base.OnConnectedAsync();
    }

    public Task<IReadOnlyList<Notification>> ListInitial()
    {
        var username = Context.User?.Identity?.Name ?? string.Empty;
        return Task.FromResult(_store.ListFor(username));
    }

    internal static string GroupName(string username) => $"user:{username}";
}
