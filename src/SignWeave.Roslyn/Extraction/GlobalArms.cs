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
///   annotation, is joined with the global one (#261): the action writes its body, and whatever
///   the declaration stands for (an exception middleware) writes the global body for the same
///   operation. Identical bodies are one; different bodies are their union, reported with
///   <c>SW2004</c>; an arm of the action without a body gets the global body as an optional one.</item>
///   <item>An arm of the action without a body, for a status authorization derives too
///   (<c>UnauthorizedHttpResult</c>, <c>ForbidHttpResult</c>), is the derived arm, which has the
///   global body: the middleware answers that status with it.</item>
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
    /// <param name="warn">Receives the message for an arm whose own body and global body differ (<c>SW2004</c>).</param>
    /// <returns>
    /// <c>Arms</c>: the arms of the operation, still to be merged by status: the action's own,
    /// joined with the global arm of their status, the derived arms, typed where a global
    /// declaration says so, and the other global arms.
    /// <c>Declared</c>: the statuses among them that a global declaration describes.
    /// <c>OwnEmpty</c>: those among them whose arm of the action has no body of its own, which
    /// status code pages fill (<see cref="WithProblemDetails"/>).
    /// </returns>
    public static (IReadOnlyList<RestResponse> Arms, IReadOnlySet<int> Declared, IReadOnlySet<int> OwnEmpty) Apply(
        IReadOnlyList<RestResponse> own,
        IReadOnlyList<RestResponse> derived,
        IReadOnlyList<GlobalResponse> global,
        Func<TypeRef?> defaultErrorBody,
        TypeRegistry registry,
        Action<string>? warn = null)
    {
        var applied = new HashSet<int>();
        var ownEmpty = new HashSet<int>();
        var ownArms = own.ToList();
        var others = derived.ToList();
        foreach (var declared in global)
        {
            if (Arm(declared, defaultErrorBody, registry) is not { } arm)
                continue;

            var derivedIndex = others.FindIndex(a => a.StatusCode == declared.StatusCode);
            var ownIndex = ownArms.FindIndex(a => a.StatusCode == declared.StatusCode);
            // A global 401 or 403 is no arm of an operation the middleware never answers with it.
            if (derivedIndex < 0 && declared.StatusCode is 401 or 403)
                continue;

            if (ownIndex >= 0)
            {
                // A declaration without a body has nothing to add to the action's own arm.
                if (arm.BodyTypes.Count == 0)
                    continue;

                if (ownArms[ownIndex].BodyTypes.Count > 0 || derivedIndex < 0)
                {
                    if (ownArms[ownIndex].BodyTypes.Count == 0)
                        ownEmpty.Add(declared.StatusCode);
                    ownArms[ownIndex] = Join(ownArms[ownIndex], arm, warn);
                    // A derived arm of the status stands for the middleware's response, whose
                    // body is the global one: the joined arm has it.
                    if (derivedIndex >= 0)
                        others.RemoveAt(derivedIndex);
                    applied.Add(declared.StatusCode);
                    continue;
                }

                // The action's own empty 401 or 403 is the middleware's arm, which has the
                // declared body.
                ownArms.RemoveAt(ownIndex);
            }

            if (derivedIndex >= 0)
                others[derivedIndex] = arm; // The declared body, not an optional one.
            else
                others.Add(arm);
            applied.Add(declared.StatusCode);
        }
        return ([.. ownArms, .. others], applied, ownEmpty);
    }

    /// <summary>
    /// The action's own arm of a status joined with the global arm of that status (#261).
    /// <list type="bullet">
    ///   <item>An own arm without a body gets the global body, optional: the action answers the
    ///   status without one.</item>
    ///   <item>An own arm that has the global body already stays as it is.</item>
    ///   <item>An own arm with another body has both, and <c>SW2004</c> says so: TypeScript types
    ///   the union, .NET a <c>JsonElement</c>.</item>
    /// </list>
    /// </summary>
    private static RestResponse Join(RestResponse own, RestResponse global, Action<string>? warn)
    {
        if (own.BodyTypes.Count == 0)
            return own with { BodyTypes = global.BodyTypes, IsBodyOptional = true, ContentType = global.ContentType };

        var added = global.BodyTypes
            .Where(body => own.BodyTypes.All(o => ResponseMerger.Key(o) != ResponseMerger.Key(body)))
            .ToList();
        if (added.Count == 0)
            return own;

        warn?.Invoke(
            $"status {own.StatusCode} has {string.Join(", ", own.BodyTypes.Select(ResponseMerger.Display))} from the action "
            + $"and {string.Join(", ", added.Select(ResponseMerger.Display))} from the global declaration (responses.global), "
            + "and the server answers with either. TypeScript clients type the body as a union of them; .NET clients fall back to JsonElement.");
        return own with { BodyTypes = [.. own.BodyTypes, .. added] };
    }

    /// <summary>
    /// Status code pages with ProblemDetails (ADR 0032): every error arm (4xx, 5xx) without a
    /// body, a handler arm and a derived arm alike, has an optional ProblemDetails body. It is
    /// optional because the middleware only fills what passes it: not a response of a middleware
    /// registered before it, and not one a proxy answers. An arm a global declaration describes
    /// (<paramref name="declared"/>) stays as declared, except where the action's own arm of
    /// that status has no body (<paramref name="ownEmpty"/>, #261): the pages fill the action's
    /// empty response, the middleware writes the global body, so the arm has both.
    /// </summary>
    public static IReadOnlyList<RestResponse> WithProblemDetails(IReadOnlyList<RestResponse> arms, IReadOnlySet<int> declared, IReadOnlySet<int> ownEmpty)
        => arms
            .Select(arm => arm.StatusCode is >= 400 and <= 599 && arm.BodyTypes.Count == 0 && !declared.Contains(arm.StatusCode)
                ? arm with
                {
                    Type = new NamedTypeRef { Target = ProblemDetailsId },
                    IsBodyOptional = true,
                    ContentType = "application/problem+json",
                }
                : ownEmpty.Contains(arm.StatusCode) && !arm.BodyTypes.Any(b => b is NamedTypeRef { TypeArguments.Count: 0 } n && n.Target == ProblemDetailsId)
                    ? arm with { BodyTypes = [new NamedTypeRef { Target = ProblemDetailsId }, .. arm.BodyTypes], IsBodyOptional = true }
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
