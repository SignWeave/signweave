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
///   operation. Identical bodies are one; different bodies are forms of the arm, which a client
///   tells apart where it can (#269); an arm of the action without a body gets the global body as
///   an optional one.</item>
///   <item>An arm of the action without a body, for a status authorization derives too
///   (<c>UnauthorizedHttpResult</c>, <c>ForbidHttpResult</c>), is the derived arm, which has the
///   global body: the middleware answers that status with it.</item>
/// </list>
/// </summary>
internal static class GlobalArms
{
    private static readonly TypeId ProblemDetailsId = new("Microsoft.AspNetCore.Mvc.ProblemDetails");
    private static readonly TypeId HttpValidationProblemDetailsId = new("Microsoft.AspNetCore.Http.HttpValidationProblemDetails");

    /// <summary>
    /// The global declarations that may apply to an operation. An entry of <c>responses.global</c>
    /// with <c>scope: answered</c> (#358) is passed on, status by status, only where the operation
    /// answers the status without any global declaration: an arm the action declares (its return
    /// type, an annotation, a convention, a result type of the backend's own, with a body or
    /// without one), one authorization derives, model validation's 400, or a status a return
    /// statement of the action visibly writes (<see cref="AnsweredStatuses.ErrorStatusesWritten"/>).
    /// Every other declaration is passed on as before. <see cref="Apply"/> decides the rest as for
    /// an entry without the key; where a scoped entry is not passed on, the operation is what it
    /// would be without the entry.
    /// </summary>
    /// <param name="global">The app-wide declarations.</param>
    /// <param name="own">The arms the action declares.</param>
    /// <param name="derived">The arms authorization derives.</param>
    /// <param name="validates">Whether the operation gets the arm of model validation (ADR 0035).</param>
    /// <param name="written">Gives the error statuses the action's return statements write; asked only where an entry has the key.</param>
    public static IReadOnlyList<GlobalResponse> InScope(
        IReadOnlyList<GlobalResponse> global, IReadOnlyList<RestResponse> own, IReadOnlyList<RestResponse> derived, bool validates,
        Func<IReadOnlySet<int>> written)
    {
        if (!global.Any(g => g.OnlyWhereAnswered))
            return global;
        var answered = own.Concat(derived).Select(a => a.StatusCode).ToHashSet();
        if (validates)
            answered.Add(400);
        answered.UnionWith(written());
        return global.Where(g => !g.OnlyWhereAnswered || answered.Contains(g.StatusCode)).ToList();
    }

    /// <param name="own">The arms the action declares: its return type's, with annotations applied.</param>
    /// <param name="emptyInReturnType">
    /// The error statuses the return type answers both empty and with a body
    /// (<c>Results&lt;NotFound, NotFound&lt;T&gt;&gt;</c>), whose members are one arm already (#334).
    /// </param>
    /// <param name="derived">The arms authorization derives, without a body.</param>
    /// <param name="global">The app-wide declarations.</param>
    /// <param name="defaultErrorBody">The body of an error status declared without a type, as for an annotation (ADR 0019).</param>
    /// <param name="registry">Receives the references to the body types.</param>
    /// <returns>
    /// <c>Arms</c>: the arms of the operation, still to be merged by status: the action's own,
    /// joined with the global arm of their status, the derived arms, typed where a global
    /// declaration says so, and the other global arms.
    /// <c>Declared</c>: the statuses among them that a global declaration describes.
    /// <c>OwnEmpty</c>: the error statuses with an empty answer, which status code pages fill
    /// (<see cref="WithProblemDetails"/>), where the merged arm has a body all the same: an empty
    /// arm of the action next to a global body joined with it (#261) or next to another arm of the
    /// action for the status with a body (#334), and the middleware's empty 401 or 403 whose status
    /// no global declaration names, next to a body of the action (#344).
    /// </returns>
    public static (IReadOnlyList<RestResponse> Arms, IReadOnlySet<int> Declared, IReadOnlySet<int> OwnEmpty) Apply(
        IReadOnlyList<RestResponse> own,
        IReadOnlySet<int> emptyInReturnType,
        IReadOnlyList<RestResponse> derived,
        IReadOnlyList<GlobalResponse> global,
        Func<TypeRef?> defaultErrorBody,
        TypeRegistry registry)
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
                    ownArms[ownIndex] = Join(ownArms[ownIndex], arm);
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

        // An error status the action answers empty and with a body of its own (#334): the
        // empty answer is filled by status code pages, the other is not, so the merged arm needs
        // both. The merge by status would otherwise lose that one of them was empty. Either the
        // two are arms of their own here (an annotation, a convention or a result type of the
        // backend next to the return type's empty member), or they are members of the return
        // type's Results<…>, which the return type's arms have merged already. An empty 401 or
        // 403 that is the derived arm (above) is gone from the list.
        foreach (var arm in ownArms)
        {
            if (arm.StatusCode is >= 400 and <= 599 && arm.BodyTypes.Count == 0
                && ownArms.Any(other => other.StatusCode == arm.StatusCode && other.BodyTypes.Count > 0))
                ownEmpty.Add(arm.StatusCode);
        }
        foreach (var status in emptyInReturnType)
        {
            if (ownArms.Any(arm => arm.StatusCode == status && arm.BodyTypes.Count > 0))
                ownEmpty.Add(status);
        }

        // The middleware's empty 401 or 403 next to a body the action declares for that status
        // (#344): status code pages fill the middleware's answer as they fill the action's own
        // empty one, so the merged arm needs both, as above. A status a global declaration names,
        // with a body or without one (typeof(void)), stays as declared: the declaration says what
        // the middleware writes (ADR 0032, sections 5 and 7).
        foreach (var arm in derived)
        {
            if (arm.BodyTypes.Count == 0 && !global.Any(g => g.StatusCode == arm.StatusCode)
                && ownArms.Any(other => other.StatusCode == arm.StatusCode && other.BodyTypes.Count > 0))
                ownEmpty.Add(arm.StatusCode);
        }
        return ([.. ownArms, .. others], applied, ownEmpty);
    }

    /// <summary>
    /// The action's own arm of a status joined with the global arm of that status (#261).
    /// <list type="bullet">
    ///   <item>An own arm without a body gets the global body, optional: the action answers the
    ///   status without one.</item>
    ///   <item>An own arm that has the global body already stays as it is.</item>
    ///   <item>An own arm with another body has both, as forms of the arm that a client tells
    ///   apart where it can (<see cref="BodyForms"/>, #269).</item>
    /// </list>
    /// </summary>
    private static RestResponse Join(RestResponse own, RestResponse global)
    {
        if (own.BodyTypes.Count == 0)
            return own with { BodyTypes = global.BodyTypes, IsBodyOptional = true, ContentType = global.ContentType };

        var added = global.BodyTypes
            .Where(body => own.BodyTypes.All(o => ResponseMerger.Key(o) != ResponseMerger.Key(body)))
            .ToList();
        if (added.Count == 0)
            return own;

        return own with { BodyTypes = [.. own.BodyTypes, .. added] };
    }

    /// <summary>
    /// Status code pages with ProblemDetails (ADR 0032): every error arm (4xx, 5xx) without a
    /// body, a handler arm and a derived arm alike, has an optional ProblemDetails body. It is
    /// optional because the middleware only fills what passes it: not a response of a middleware
    /// registered before it, and not one a proxy answers. An arm a global declaration describes
    /// (<paramref name="declared"/>) stays as declared, except where the action's own arm of
    /// that status has no body (<paramref name="ownEmpty"/>): the pages fill the action's empty
    /// response, and the other body of the status (the global one, #261, or the action's own
    /// other answer, #334) arrives as it is, so the arm has both.
    /// </summary>
    /// <param name="arms">The operation's arms, merged by status.</param>
    /// <param name="declared">The statuses a global declaration describes.</param>
    /// <param name="ownEmpty">The statuses whose empty arm of the action is filled next to another body (<see cref="Apply"/>).</param>
    /// <param name="registry">Notes the problems the framework writes as problem JSON.</param>
    /// <param name="problemJsonDeclared">
    /// The statuses for which the source declares a body that is no <c>ProblemDetails</c> as
    /// <c>application/problem+json</c> (an annotation's content type). There the pages' problem is
    /// not marked as the only body written with that content type, so the content type does not
    /// tell the two apart (ADR 0038, evidence 4, #334).
    /// </param>
    /// <param name="validationProblemCoversIt">
    /// The operation returns <c>TypedResults.ValidationProblem</c> in a backend with the
    /// ProblemDetails service (#343): <c>errors</c> of <c>HttpValidationProblemDetails</c> is then
    /// optional, so that type covers the pages' problem, which has the same members without
    /// <c>errors</c>. An arm with it gets no <c>ProblemDetails</c> next to it, only an optional body.
    /// </param>
    public static IReadOnlyList<RestResponse> WithProblemDetails(
        IReadOnlyList<RestResponse> arms, IReadOnlySet<int> declared, IReadOnlySet<int> ownEmpty, IReadOnlySet<int> problemJsonDeclared, TypeRegistry registry,
        bool validationProblemCoversIt = false)
        => arms
            .Select(arm => arm.StatusCode is >= 400 and <= 599 && arm.BodyTypes.Count == 0 && !declared.Contains(arm.StatusCode)
                ? arm with
                {
                    Type = registry.Problem(new NamedTypeRef { Target = ProblemDetailsId }),
                    IsBodyOptional = true,
                    ContentType = "application/problem+json",
                }
                : ownEmpty.Contains(arm.StatusCode) && validationProblemCoversIt
                    && arm.BodyTypes.Any(b => b is NamedTypeRef { TypeArguments.Count: 0 } n && n.Target == HttpValidationProblemDetailsId)
                    ? arm with { IsBodyOptional = true }
                // A body of the any-type reads the problem as it is: nothing to add (#334).
                : ownEmpty.Contains(arm.StatusCode)
                    && !arm.BodyTypes.Any(b => b is NamedTypeRef { TypeArguments.Count: 0 } n && n.Target == ProblemDetailsId)
                    && !arm.BodyTypes.Any(b => b is PrimitiveRef { Kind: PrimitiveKind.Object })
                    ? arm with
                    {
                        BodyTypes =
                        [
                            problemJsonDeclared.Contains(arm.StatusCode)
                                ? new NamedTypeRef { Target = ProblemDetailsId }
                                : registry.Problem(new NamedTypeRef { Target = ProblemDetailsId }),
                            .. arm.BodyTypes,
                        ],
                        IsBodyOptional = true,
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
                : new RestResponse { StatusCode = declared.StatusCode, Type = TypeRefBuilder.BuildJson(type, registry), ContentType = "application/json" };
        }

        // No type: the default error body, as for an annotation without one (ADR 0019).
        return new RestResponse { StatusCode = declared.StatusCode, Type = defaultErrorBody() };
    }
}
