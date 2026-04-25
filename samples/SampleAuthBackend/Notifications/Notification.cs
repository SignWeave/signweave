namespace SampleAuthBackend.Notifications;

public sealed record Notification(
    Guid Id,
    string Title,
    string Body,
    DateTimeOffset CreatedAt);
