namespace SignWeave.Config;

/// <summary>
/// The <c>responses</c> block of <c>signweave.yaml</c> (ADR 0032): what the backend answers
/// app-wide, outside its actions. SignWeave detects these settings in the backend's source; a
/// key here declares the same thing and, when present, replaces the detection of that setting.
/// </summary>
public sealed record ResponsesConfig
{
    /// <summary>
    /// The global arms: a body type and the statuses it is written for, for every operation.
    /// Null (the key is absent): the global response type filters in the source apply. An empty
    /// list declares that there are none.
    /// </summary>
    public List<GlobalResponseConfig>? Global { get; init; }
}

/// <summary>One entry of <c>responses.global</c>: a type and the statuses it is the body of.</summary>
public sealed record GlobalResponseConfig
{
    /// <summary>The body type by its full name, e.g. <c>MyApp.Errors.ApiError</c>.</summary>
    public string? Type { get; init; }

    /// <summary>The status codes the type is written for. Only error statuses (4xx, 5xx) are global arms.</summary>
    public List<int> Statuses { get; init; } = [];

    /// <summary>Whether a status can be a global arm: an error status, 400 to 599.</summary>
    public static bool IsErrorStatus(int status) => status is >= 400 and <= 599;
}
