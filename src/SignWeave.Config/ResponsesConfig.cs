using YamlDotNet.RepresentationModel;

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

    /// <summary>
    /// A member the backend writes into the framework's problems, whose value says whether a
    /// problem is a validation problem (#358). Null (the key is absent): an arm that has the
    /// framework's plain <c>ProblemDetails</c> next to a validation problem cannot be told apart,
    /// and warning <c>SW2038</c> says so. SignWeave cannot read such a member from the source.
    /// </summary>
    public ProblemDiscriminatorConfig? ProblemDiscriminator { get; init; }

    /// <summary>
    /// Where the backend registers <c>AddProblemDetails()</c> relative to MVC (#383):
    /// <c>beforeControllers</c> (before <c>AddControllers()</c> and its siblings, so the service's
    /// own problem writer writes a problem of a controller action, with the members of a subclass)
    /// or <c>afterControllers</c> (MVC's writer writes it, without them). Null (the key is absent):
    /// SignWeave reads the order from the source where it is certain (#368), and keeps to "after"
    /// where it is not. The key is believed: a wrong <c>beforeControllers</c> makes the client
    /// require members the server leaves out.
    /// </summary>
    public string? ProblemDetailsOrder { get; init; }

    /// <summary><see cref="InvalidModelState"/> as a value, or null when unset. Throws <see cref="ConfigException"/> for an unknown value.</summary>
    public InvalidModelStateResponse? ResolveInvalidModelState()
        => Resolve<InvalidModelStateResponse>(InvalidModelState, "invalidModelState", "validation, all, none");

    /// <summary><see cref="EmptyErrorBody"/> as a value, or null when unset. Throws <see cref="ConfigException"/> for an unknown value.</summary>
    public EmptyErrorBody? ResolveEmptyErrorBody()
        => Resolve<EmptyErrorBody>(EmptyErrorBody, "emptyErrorBody", "problemDetails, none");

    /// <summary><see cref="ProblemDetailsOrder"/> as a value, or null when unset. Throws <see cref="ConfigException"/> for an unknown value.</summary>
    public ProblemDetailsOrder? ResolveProblemDetailsOrder()
        => Resolve<ProblemDetailsOrder>(ProblemDetailsOrder, "problemDetailsOrder", "beforeControllers, afterControllers");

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
        return ByName<T>(value) ?? throw new ConfigException($"Unrecognised responses.{key} '{value}'. Expected one of: {expected}.");
    }

    /// <summary>
    /// The member of <typeparamref name="T"/> whose name is <paramref name="value"/>, whatever its
    /// case; null for anything else. Only a name is a value of a key: not a number (<c>1</c>,
    /// <c>-1</c>, <c>+1</c>) and not a list of names (<c>all, answered</c>), which
    /// <c>Enum.TryParse</c> would accept.
    /// </summary>
    internal static T? ByName<T>(string value)
        where T : struct, Enum
        => Enum.GetNames<T>().FirstOrDefault(name => string.Equals(name, value.Trim(), StringComparison.OrdinalIgnoreCase)) is { } name
            ? Enum.Parse<T>(name)
            : null;
}

/// <summary>One entry of <c>responses.global</c>: a type and the statuses it is the body of.</summary>
public sealed record GlobalResponseConfig
{
    /// <summary>The body type by its full name, e.g. <c>MyApp.Errors.ApiError</c>.</summary>
    public string? Type { get; init; }

    /// <summary>The status codes the type is written for. Only error statuses (4xx, 5xx) are global arms.</summary>
    public List<int> Statuses { get; init; } = [];

    /// <summary>
    /// Which operations get the arm (#358): <c>all</c> (the default) or <c>answered</c>, only
    /// those that have an arm for the status already, from anything but <c>responses.global</c>.
    /// </summary>
    public string? Scope { get; init; }

    /// <summary><see cref="Scope"/> as a value, <see cref="GlobalResponseScope.All"/> when unset. Throws <see cref="ConfigException"/> for an unknown value.</summary>
    /// <param name="index">The entry's index in <c>responses.global</c>, for the message.</param>
    public GlobalResponseScope ResolveScope(int index)
    {
        if (string.IsNullOrWhiteSpace(Scope))
            return GlobalResponseScope.All;
        return ResponsesConfig.ByName<GlobalResponseScope>(Scope)
            ?? throw new ConfigException($"Unrecognised responses.global[{index}].scope '{Scope}'. Expected one of: all, answered.");
    }

    /// <summary>
    /// Refuses a <c>scope</c> that is no single value, which the deserializer would refuse
    /// without naming the key.
    /// </summary>
    internal static void CheckShape(YamlMappingNode root)
    {
        if (Child(root, "responses") is not YamlMappingNode responses || Child(responses, "global") is not YamlSequenceNode global)
            return;
        for (var i = 0; i < global.Children.Count; i++)
        {
            if (global.Children[i] is YamlMappingNode entry && Child(entry, "scope") is { } scope and not YamlScalarNode)
                throw new ConfigException($"responses.global[{i}].scope is a single value: all or answered.");
        }

        static YamlNode? Child(YamlMappingNode mapping, string key)
            => mapping.Children.FirstOrDefault(c => c.Key is YamlScalarNode { Value: { } k } && k == key).Value;
    }

    /// <summary>Whether a status can be a global arm: an error status, 400 to 599.</summary>
    public static bool IsErrorStatus(int status) => status is >= 400 and <= 599;
}

/// <summary>
/// <c>responses.problemDiscriminator</c> (#358): the member the backend writes into the framework's
/// <c>ProblemDetails</c>, <c>HttpValidationProblemDetails</c> and <c>ValidationProblemDetails</c>,
/// and its values, by which a client tells a plain problem from a validation problem in one arm.
/// </summary>
public sealed record ProblemDiscriminatorConfig
{
    /// <summary>The member's wire name, e.g. <c>$type</c>. Compared whatever its case, as System.Text.Json reads it.</summary>
    public string? Property { get; init; }

    /// <summary>The value the backend writes into a plain <c>ProblemDetails</c>.</summary>
    public string? Problem { get; init; }

    /// <summary>The values the backend writes into a validation problem, one of them per answer.</summary>
    public List<string>? Validation { get; init; }

    /// <summary>
    /// Refuses the shapes the deserializer would refuse without naming the key: the key itself
    /// not a mapping, <c>property</c> or <c>problem</c> not a single value, <c>validation</c> not
    /// a list of single values. An empty key (<c>problemDiscriminator:</c>) reads as absent.
    /// </summary>
    internal static void CheckShape(YamlMappingNode root)
    {
        const string Path = "responses.problemDiscriminator";
        if (Child(root, "responses") is not YamlMappingNode responses || Child(responses, "problemDiscriminator") is not { } node)
            return;
        if (node is YamlScalarNode { Value: null or "" or "~" or "null" })
            return;
        if (node is not YamlMappingNode entry)
            throw new ConfigException($"{Path} is a mapping with 'property', 'problem' and 'validation', e.g. property: $type, problem: problem, validation: [validation].");
        foreach (var name in (string[])["property", "problem"])
        {
            if (Child(entry, name) is { } value and not YamlScalarNode)
                throw new ConfigException($"{Path}.{name} is a single value, not a list or a mapping.");
        }
        if (Child(entry, "validation") is { } values
            && (values is not YamlSequenceNode sequence || sequence.Children.Any(v => v is not YamlScalarNode)))
        {
            throw new ConfigException($"{Path}.validation is a list of values, e.g. [validation]; write a single value as a list of one.");
        }

        static YamlNode? Child(YamlMappingNode mapping, string key)
            => mapping.Children.FirstOrDefault(c => c.Key is YamlScalarNode { Value: { } k } && k == key).Value;
    }

    /// <summary>
    /// Checks the entry: a member name, a value for the plain problem, at least one for the
    /// validation problems, none empty, and no value for both. Throws <see cref="ConfigException"/>.
    /// </summary>
    internal void Validate()
    {
        const string Path = "responses.problemDiscriminator";
        if (string.IsNullOrWhiteSpace(Property))
            throw new ConfigException($"{Path} needs a 'property': the name of the member the backend writes into its problems, e.g. $type.");
        if (string.IsNullOrWhiteSpace(Problem))
            throw new ConfigException($"{Path} needs a 'problem': the value of '{Property}' in a plain ProblemDetails, e.g. problem.");
        if (Validation is not { Count: > 0 })
            throw new ConfigException($"{Path} needs at least one value in 'validation': the value of '{Property}' in a validation problem, e.g. [validation].");
        if (Validation.Any(string.IsNullOrWhiteSpace))
            throw new ConfigException($"{Path}.validation has an empty value; every value is one the backend writes.");
        if (Validation.Contains(Problem, StringComparer.Ordinal))
            throw new ConfigException($"{Path}: '{Problem}' is the value of 'problem' and of 'validation'; a value says one kind of problem.");
        if (Validation.GroupBy(v => v, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1) is { } twice)
            throw new ConfigException($"{Path}.validation lists '{twice.Key}' twice.");
    }
}

/// <summary>Which operations an entry of <c>responses.global</c> gives its arm (<c>responses.global[].scope</c>, #358).</summary>
public enum GlobalResponseScope
{
    /// <summary>Every operation, for each declared status: the default.</summary>
    All,

    /// <summary>
    /// Only an operation that has an arm for the status already, from anything but an entry of
    /// <c>responses.global</c>: its return type, an annotation, a convention, model validation,
    /// authorization. Judged per status, before any global entry is applied.
    /// </summary>
    Answered,
}

/// <summary>Where the backend registers <c>AddProblemDetails()</c> relative to MVC (<c>responses.problemDetailsOrder</c>, #383).</summary>
public enum ProblemDetailsOrder
{
    /// <summary>Before <c>AddControllers()</c> and its siblings: the service's own problem writer comes first.</summary>
    BeforeControllers,

    /// <summary>After MVC: MVC's problem writer comes first.</summary>
    AfterControllers,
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
