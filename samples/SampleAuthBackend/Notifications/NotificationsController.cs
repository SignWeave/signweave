using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace SampleAuthBackend.Notifications;

[ApiController]
[Authorize]
[Route("notifications")]
public sealed class NotificationsController : ControllerBase
{
    private readonly INotificationStore _store;

    public NotificationsController(INotificationStore store) => _store = store;

    [HttpGet]
    public ActionResult<IReadOnlyList<Notification>> List()
        => Ok(_store.ListFor(User.Identity?.Name ?? string.Empty));
}
