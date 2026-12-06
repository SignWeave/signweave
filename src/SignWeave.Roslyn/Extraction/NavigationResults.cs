using Microsoft.CodeAnalysis;

namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// The results an action answers with that navigate (#335): a redirect, a challenge, a sign-in or
/// a sign-out. What arrives for them is decided at run time, by the redirect's target or by the
/// authentication scheme: a 302 with <c>Location</c>, a 401 or 403 with <c>Location</c> for an API
/// endpoint of a cookie scheme (.NET 10), a 200 with <c>Set-Cookie</c> for a sign-in without a
/// redirect URI, a 500 without a scheme. A client that follows redirects gets what the target
/// answers. Only what the return type shows is read: the type itself, a member of
/// <c>Results&lt;…&gt;</c> at any depth, also in <c>Task&lt;…&gt;</c> or <c>ValueTask&lt;…&gt;</c>;
/// not what an <c>IActionResult</c> or <c>IResult</c> returns.
/// </summary>
/// <remarks>
/// <c>ForbidHttpResult</c> and <c>ForbidResult</c> are not counted: they are the 403 arm, as the
/// 403 that authorization derives is (ADR 0018), although a cookie scheme answers both with a
/// redirect to its access-denied page on a controller without <c>[ApiController]</c>.
/// </remarks>
internal static class NavigationResults
{
    private const string HttpResultsNamespace = "Microsoft.AspNetCore.Http.HttpResults";

    /// <summary>The navigating types of <c>HttpResults</c>, by name.</summary>
    private static readonly HashSet<string> HttpResults = new(StringComparer.Ordinal)
    {
        "RedirectHttpResult",
        "RedirectToRouteHttpResult",
        "ChallengeHttpResult",
        "SignInHttpResult",
        "SignOutHttpResult",
    };

    /// <summary>The navigating result classes of MVC, by full name; a class derived from one counts as well.</summary>
    private static readonly HashSet<string> MvcClasses = new(StringComparer.Ordinal)
    {
        "Microsoft.AspNetCore.Mvc.RedirectResult",
        "Microsoft.AspNetCore.Mvc.LocalRedirectResult",
        "Microsoft.AspNetCore.Mvc.RedirectToActionResult",
        "Microsoft.AspNetCore.Mvc.RedirectToRouteResult",
        "Microsoft.AspNetCore.Mvc.RedirectToPageResult",
        "Microsoft.AspNetCore.Mvc.ChallengeResult",
        "Microsoft.AspNetCore.Mvc.SignInResult",
        "Microsoft.AspNetCore.Mvc.SignOutResult",
    };

    /// <summary>
    /// The members of <c>HttpResults</c> that are an error status whatever the action does: they
    /// leave an action that answers only with navigations otherwise one that does. A problem is an
    /// error by its definition (RFC 9457), whichever status the action gives it.
    /// </summary>
    private static readonly HashSet<string> Errors = new(StringComparer.Ordinal)
    {
        "BadRequest",
        "ValidationProblem",
        "UnauthorizedHttpResult",
        "ForbidHttpResult",
        "NotFound",
        "Conflict",
        "UnprocessableEntity",
        "InternalServerError",
        "ProblemHttpResult",
    };

    /// <summary>The navigating types the return type shows, in the order of the type, once each.</summary>
    public static IReadOnlyList<INamedTypeSymbol> Of(ITypeSymbol returnType)
        => Members(returnType).Where(IsNavigation).Distinct<INamedTypeSymbol>(SymbolEqualityComparer.Default).ToList();

    /// <summary>
    /// Whether the action answers with nothing but navigations and errors (#335): its return type
    /// shows a navigating type, every other type it shows is an error, and nothing declares a
    /// success status: no annotation, no <c>[Produces]</c> type, no API convention, and no result
    /// type of the backend's own through <c>IEndpointMetadataProvider</c> (a class derived from
    /// <c>RedirectResult</c> that declares a 200 with a body, #333). Where something else could be
    /// a success (<c>Ok&lt;T&gt;</c>, <c>JsonHttpResult&lt;T&gt;</c>, a result type of the
    /// backend's own, metadata that cannot be read), it is not.
    /// </summary>
    /// <remarks>
    /// The classification is settled before the operations are extracted, once for every target
    /// (ADR 0039), so it cannot read the operation's final arms, which depend on the target's run
    /// (the response metadata filters, the global arms). It reads the sources that can declare a
    /// success status of the action itself, the same ones the arms are made of.
    /// </remarks>
    public static bool IsOnly(IMethodSymbol action, INamedTypeSymbol controller, Analysis.SemanticModels? models)
    {
        var members = Members(action.ReturnType).ToList();
        if (!members.Any(IsNavigation) || !members.All(m => IsNavigation(m) || IsError(m)))
            return false;
        if (ResponseAnnotations.DeclaresSuccess(action, controller))
            return false;
        if (OwnResultMetadata.Of(action.ReturnType, models).Any(r => r.Unread.Count > 0 || r.Annotations.Any(a => a.StatusCode is >= 200 and < 300)))
            return false;
        // A convention applies only under [ApiController] and without response metadata filters,
        // which is not known here: one that would declare a success keeps the action as it is.
        return ApiConventions.Of(action, controller, isApiController: true, responseMetadataFilters: false) is not { } convention
            || (convention.Unreadable is null && !convention.Statuses.Any(s => s.StatusCode is >= 200 and < 300));
    }

    /// <summary>
    /// Whether the return type is a navigating type itself, also in a <c>Task</c> or a
    /// <c>ValueTask</c>, not a member of <c>Results&lt;…&gt;</c>: <c>SW2028</c> says what such a
    /// result answers, and <c>SW2006</c>'s advice to declare a success does not fit it (#335).
    /// </summary>
    public static bool IsReturnType(ITypeSymbol returnType)
        => Unwrap(returnType) is INamedTypeSymbol named && !IsResults(named) && IsNavigation(named);

    /// <summary>What a navigation stands for in a sentence: <c>a redirect</c>, <c>a challenge</c>, <c>a sign-in</c>, <c>a sign-out</c>.</summary>
    public static string Describe(INamedTypeSymbol type)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            var name = current.Name;
            if (name.StartsWith("Redirect", StringComparison.Ordinal) || name == "LocalRedirectResult")
                return "a redirect";
            if (name.StartsWith("Challenge", StringComparison.Ordinal))
                return "a challenge";
            if (name.StartsWith("SignIn", StringComparison.Ordinal))
                return "a sign-in";
            if (name.StartsWith("SignOut", StringComparison.Ordinal))
                return "a sign-out";
        }
        return "a navigation";
    }

    private static IEnumerable<INamedTypeSymbol> Members(ITypeSymbol returnType)
    {
        if (Unwrap(returnType) is not INamedTypeSymbol named)
            return [];
        return IsResults(named) ? OwnResultMetadata.Members(named) : [named];
    }

    private static ITypeSymbol Unwrap(ITypeSymbol returnType)
        => returnType is INamedTypeSymbol { TypeArguments.Length: 1 } task
           && task.OriginalDefinition.ToDisplayString() is "System.Threading.Tasks.Task<TResult>" or "System.Threading.Tasks.ValueTask<TResult>"
            ? task.TypeArguments[0]
            : returnType;

    private static bool IsResults(INamedTypeSymbol named)
        => named.ContainingNamespace?.ToDisplayString() == HttpResultsNamespace && named.OriginalDefinition.Name == "Results" && named.TypeArguments.Length >= 1;

    private static bool IsNavigation(INamedTypeSymbol type)
    {
        if (type.ContainingNamespace?.ToDisplayString() == HttpResultsNamespace)
            return HttpResults.Contains(type.OriginalDefinition.Name);
        for (var current = type; current is not null; current = current.BaseType)
        {
            if (MvcClasses.Contains(current.OriginalDefinition.ToDisplayString()))
                return true;
        }
        return false;
    }

    private static bool IsError(INamedTypeSymbol type)
        => type.ContainingNamespace?.ToDisplayString() == HttpResultsNamespace && Errors.Contains(type.OriginalDefinition.Name);
}
