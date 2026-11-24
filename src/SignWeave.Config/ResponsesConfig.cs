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

    /// <summary>
    /// What the server writes into an error response (4xx, 5xx) that has no body:
    /// <c>problemDetails</c> (<c>AddProblemDetails()</c> with <c>UseStatusCodePages()</c>) or
    /// <c>none</c>.
    /// </summary>
    public string? EmptyErrorBody { get; init; }

    /// <summary>
    /// What <c>AuthorizationOptions.FallbackPolicy</c> requires of the operations without
    /// authorization metadata of their own: <c>none</c>, <c>authenticated</c> (401) or
    /// <c>policy</c> (401 and 403).
    /// </summary>
    public string? FallbackAuthorization { get; init; }

    /// <summary>
    /// What <c>MapControllers().RequireAuthorization(…)</c> requires of every operation:
    /// <c>none</c>, <c>authenticated</c> (401) or <c>policy</c> (401 and 403).
    /// </summary>
    public string? ControllerAuthorization { get; init; }

    /// <summary>
    /// Which operations of a controller with <c>[ApiController]</c> get the 400 arm of the
    /// framework's automatic model validation (ADR 0035):
    /// <c>validation</c> (the default: those that read something that is validated),
    /// <c>all</c> (every operation the framework can answer that way) or <c>none</c> (the
    /// response is turned off with <c>SuppressModelStateInvalidFilter</c>, or replaced by an
    /// <c>InvalidModelStateResponseFactory</c> that writes something else).
    /// </summary>
    public string? InvalidModelState { get; init; }

    /// <summary><see cref="InvalidModelState"/> as a value, or null when unset. Throws <see cref="ConfigException"/> for an unknown value.</summary>
    public InvalidModelStateResponse? ResolveInvalidModelState()
        => Resolve<InvalidModelStateResponse>(InvalidModelState, "invalidModelState", "validation, all, none");

    /// <summary><see cref="EmptyErrorBody"/> as a value, or null when unset. Throws <see cref="ConfigException"/> for an unknown value.</summary>
    public EmptyErrorBody? ResolveEmptyErrorBody()
        => Resolve<EmptyErrorBody>(EmptyErrorBody, "emptyErrorBody", "problemDetails, none");

    /// <summary><see cref="FallbackAuthorization"/> as a value, or null when unset. Throws <see cref="ConfigException"/> for an unknown value.</summary>
    public RequiredAuthorization? ResolveFallbackAuthorization()
        => Resolve<RequiredAuthorization>(FallbackAuthorization, "fallbackAuthorization", "none, authenticated, policy");

    /// <summary><see cref="ControllerAuthorization"/> as a value, or null when unset. Throws <see cref="ConfigException"/> for an unknown value.</summary>
    public RequiredAuthorization? ResolveControllerAuthorization()
        => Resolve<RequiredAuthorization>(ControllerAuthorization, "controllerAuthorization", "none, authenticated, policy");

    private static T? Resolve<T>(string? value, string key, string expected)
        where T : struct, Enum
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        // A number would parse as an enum value; only the names are values of the key.
        if (!char.IsDigit(value.Trim()[0]) && Enum.TryParse<T>(value.Trim(), ignoreCase: true, out var parsed))
            return parsed;
        throw new ConfigException($"Unrecognised responses.{key} '{value}'. Expected one of: {expected}.");
    }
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

/// <summary>What the server writes into an error response without a body (<c>responses.emptyErrorBody</c>).</summary>
public enum EmptyErrorBody
{
    None,
    ProblemDetails,
}

/// <summary>Which operations get the 400 arm of <c>[ApiController]</c>'s model validation (<c>responses.invalidModelState</c>).</summary>
public enum InvalidModelStateResponse
{
    /// <summary>None: the response is turned off or replaced, or not known.</summary>
    None,

    /// <summary>
    /// Those whose request is validated: a body, a form, a query object, a required text from
    /// the query or a header, anything with a validation attribute. Not those that only read
    /// values converted from text, such as a number in the route.
    /// </summary>
    Validation,

    /// <summary>Every operation the framework can answer with its automatic 400.</summary>
    All,
}

/// <summary>
/// What an app-wide authorization setting requires of a caller
/// (<c>responses.fallbackAuthorization</c>, <c>responses.controllerAuthorization</c>).
/// </summary>
public enum RequiredAuthorization
{
    /// <summary>Nothing: no arm is derived.</summary>
    None,

    /// <summary>An authenticated caller, and nothing else: 401.</summary>
    Authenticated,

    /// <summary>A policy with a requirement of its own: 401 and 403.</summary>
    Policy,
}
