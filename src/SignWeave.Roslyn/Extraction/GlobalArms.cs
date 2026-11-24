using SignWeave.Core.IR;
using SignWeave.Roslyn.Analysis;

namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// Applies the error responses declared once for the whole API (ADR 0032) to one operation.
/// <list type="bullet">
///   <item>Every operation gets a global arm for a declared status.</item>
///   <item>A global 401 or 403 never adds an arm. It gives its body to the arm authorization
///   derives (ADR 0018), where the operation has one: the middleware answers those statuses, and
///   an anonymous operation is never answered with them.</item>
///   <item>An arm the action declares itself for the status, through its return type or an
///   annotation, wins. Nothing is merged, so no status gets two bodies from this (SW2004).</item>
///   <item>The one exception: an arm of the action without a body, for a status authorization
///   derives too (<c>UnauthorizedHttpResult</c>, <c>ForbidHttpResult</c>). The middleware
///   answers that status with the global body, and the action's arm declares none that could
///   be lost, so the status has the global body.</item>
/// </list>
/// </summary>
internal static class GlobalArms
{
    private static readonly TypeId ProblemDetailsId = new("Microsoft.AspNetCore.Mvc.ProblemDetails");

    /// <param name="own">The arms the action declares: its return type's, with annotations applied.</param>
    /// <param name="derived">The arms authorization derives, without a body.</param>
    /// <param name="global">The app-wide declarations.</param>
    /// <param name="defaultErrorBody">The body of an error status declared without a type, as for an annotation (ADR 0019).</param>
    /// <param name="registry">Receives the references to the body types.</param>
    /// <returns>
    /// <c>Arms</c>: the arms of the operation, still to be merged by status: the action's own,
    /// the derived arms, typed where a global declaration says so, and the global arms.
    /// <c>Declared</c>: the statuses among them that a global declaration describes.
    /// </returns>
    public static (IReadOnlyList<RestResponse> Arms, IReadOnlySet<int> Declared) Apply(
        IReadOnlyList<RestResponse> own,
        IReadOnlyList<RestResponse> derived,
        IReadOnlyList<GlobalResponse> global,
        Func<TypeRef?> defaultErrorBody,
        TypeRegistry registry)
    {
        var applied = new HashSet<int>();
        var ownArms = own.ToList();
        var others = derived.ToList();
        foreach (var declared in global)
        {
            if (Arm(declared, defaultErrorBody, registry) is not { } arm)
                continue;

            var derivedIndex = others.FindIndex(a => a.StatusCode == declared.StatusCode);
            var ownIndex = ownArms.FindIndex(a => a.StatusCode == declared.StatusCode);
            if (ownIndex >= 0)
            {
                // The action's own arm wins, unless it is empty and the middleware answers the
                // status as well, with the declared body.
                if (derivedIndex < 0 || ownArms[ownIndex].BodyTypes.Count > 0 || arm.BodyTypes.Count == 0)
                    continue;
                ownArms.RemoveAt(ownIndex);
            }

            if (derivedIndex >= 0)
                others[derivedIndex] = arm; // The declared body, not an optional one.
            else if (declared.StatusCode is not (401 or 403))
                others.Add(arm);
            else
                continue;
            applied.Add(declared.StatusCode);
        }
        return ([.. ownArms, .. others], applied);
    }

    /// <summary>
    /// Status code pages with ProblemDetails (ADR 0032): every error arm (4xx, 5xx) without a
    /// body, a handler arm and a derived arm alike, has an optional ProblemDetails body. It is
    /// optional because the middleware only fills what passes it: not a response of a middleware
    /// registered before it, and not one a proxy answers. An arm a global declaration describes
    /// (<paramref name="declared"/>) stays as declared.
    /// </summary>
    public static IReadOnlyList<RestResponse> WithProblemDetails(IReadOnlyList<RestResponse> arms, IReadOnlySet<int> declared)
        => arms
            .Select(arm => arm.StatusCode is >= 400 and <= 599 && arm.BodyTypes.Count == 0 && !declared.Contains(arm.StatusCode)
                ? arm with
                {
                    Type = new NamedTypeRef { Target = ProblemDetailsId },
                    IsBodyOptional = true,
                    ContentType = "application/problem+json",
                }
                : arm)
            .ToList();

    private static RestResponse? Arm(GlobalResponse declared, Func<TypeRef?> defaultErrorBody, TypeRegistry registry)
    {
        if (declared.HasNoBody)
            return new RestResponse { StatusCode = declared.StatusCode };
        if (declared.Type is { } type)
        {
            // A file is not an error body, and a global file response is nothing a client can use.
            return FileResponses.IsFile(type)
                ? null
                : new RestResponse { StatusCode = declared.StatusCode, Type = TypeRefBuilder.Build(type, registry), ContentType = "application/json" };
        }

        // No type: the default error body, as for an annotation without one (ADR 0019).
        return new RestResponse { StatusCode = declared.StatusCode, Type = defaultErrorBody() };
    }
}
