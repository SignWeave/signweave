using Microsoft.CodeAnalysis;

namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// What a concrete MVC result class says as an action's return type (#205, ADR 0019): its
/// status, where the class fixes one, and whether it carries a value that is only known at run
/// time. The table is the framework's own classes; a test builds one action per public result
/// class of MVC and holds this table to what an instance of the class reports.
/// </summary>
internal static class MvcResultClasses
{
    private const string ActionResultInterface = "Microsoft.AspNetCore.Mvc.IActionResult";
    private const string HttpResultInterface = "Microsoft.AspNetCore.Http.IResult";
    private const string HttpResultsNamespace = "Microsoft.AspNetCore.Http.HttpResults";

    /// <summary>The classes with a fixed status that write nothing themselves.</summary>
    private static readonly Dictionary<string, int> WithoutValue = new(StringComparer.Ordinal)
    {
        ["Microsoft.AspNetCore.Mvc.OkResult"] = 200,
        ["Microsoft.AspNetCore.Mvc.EmptyResult"] = 200,
        ["Microsoft.AspNetCore.Mvc.NoContentResult"] = 204,
        ["Microsoft.AspNetCore.Mvc.BadRequestResult"] = 400,
        ["Microsoft.AspNetCore.Mvc.UnauthorizedResult"] = 401,
        ["Microsoft.AspNetCore.Mvc.NotFoundResult"] = 404,
        ["Microsoft.AspNetCore.Mvc.ConflictResult"] = 409,
        ["Microsoft.AspNetCore.Mvc.UnsupportedMediaTypeResult"] = 415,
        ["Microsoft.AspNetCore.Mvc.UnprocessableEntityResult"] = 422,
    };

    /// <summary>The classes with a fixed status and a value the action hands them.</summary>
    private static readonly Dictionary<string, int> WithValue = new(StringComparer.Ordinal)
    {
        ["Microsoft.AspNetCore.Mvc.OkObjectResult"] = 200,
        ["Microsoft.AspNetCore.Mvc.CreatedResult"] = 201,
        ["Microsoft.AspNetCore.Mvc.CreatedAtActionResult"] = 201,
        ["Microsoft.AspNetCore.Mvc.CreatedAtRouteResult"] = 201,
        ["Microsoft.AspNetCore.Mvc.AcceptedResult"] = 202,
        ["Microsoft.AspNetCore.Mvc.AcceptedAtActionResult"] = 202,
        ["Microsoft.AspNetCore.Mvc.AcceptedAtRouteResult"] = 202,
        ["Microsoft.AspNetCore.Mvc.BadRequestObjectResult"] = 400,
        ["Microsoft.AspNetCore.Mvc.UnauthorizedObjectResult"] = 401,
        ["Microsoft.AspNetCore.Mvc.NotFoundObjectResult"] = 404,
        ["Microsoft.AspNetCore.Mvc.ConflictObjectResult"] = 409,
        ["Microsoft.AspNetCore.Mvc.UnprocessableEntityObjectResult"] = 422,
    };

    /// <summary>What a result type says about the response.</summary>
    /// <param name="Status">The status the class fixes; null when it is only known at run time.</param>
    /// <param name="HasValue">Whether the class writes a value the action hands it at run time.</param>
    /// <param name="WritesNothing">
    /// Whether the class never writes a body, whatever status the action gives it: a
    /// <c>StatusCodeResult</c> and a class derived from it that the tables do not name (#267).
    /// </param>
    public readonly record struct Result(int? Status, bool HasValue, bool WritesNothing = false)
    {
        /// <summary>Whether the type says the whole response: a status, and that nothing is written.</summary>
        public bool IsKnown => Status is not null && !HasValue;
    }

    /// <summary>
    /// What <paramref name="type"/> says when it is a result that is no declaration of a body:
    /// a class or an interface that is, or implements, <c>IActionResult</c> or <c>IResult</c>.
    /// Null for any other type, for the <c>HttpResults</c> types (which say status and body in
    /// their type) and for a file result.
    /// </summary>
    /// <remarks>
    /// A class derived from one of the table has the table's entry: a status that the base
    /// class's constructor sets cannot be changed by a subclass of a <c>StatusCodeResult</c>,
    /// and for the classes with a value the entry is what the framework's own subclasses keep.
    /// Everything else (<c>ObjectResult</c>, <c>JsonResult</c>, <c>ContentResult</c>,
    /// <c>StatusCodeResult</c>, the redirects, the sign-in and challenge results, a view, a
    /// result class of the backend's own) has a status only the action's code knows.
    /// </remarks>
    public static Result? Describe(ITypeSymbol type)
    {
        if (type is not INamedTypeSymbol named
            || named.ContainingNamespace?.ToDisplayString() == HttpResultsNamespace
            || FileResponses.IsFile(named))
        {
            return null;
        }

        if (!Is(named, ActionResultInterface) && !Is(named, HttpResultInterface))
            return null;

        for (var current = named; current is not null; current = current.BaseType)
        {
            var name = current.ToDisplayString();
            if (WithoutValue.TryGetValue(name, out var status))
                return new Result(status, HasValue: false);
            if (WithValue.TryGetValue(name, out status))
                return new Result(status, HasValue: true);
        }
        // A status code alone (StatusCode(202)): the status only the action knows, never a body.
        if (InheritsFrom(named, StatusCodeResult))
            return new Result(null, HasValue: false, WritesNothing: true);
        return new Result(null, HasValue: false);
    }

    private const string StatusCodeResult = "Microsoft.AspNetCore.Mvc.StatusCodeResult";

    private static bool InheritsFrom(INamedTypeSymbol type, string name)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            if (current.ToDisplayString() == name)
                return true;
        }
        return false;
    }

    private static bool Is(INamedTypeSymbol type, string interfaceName)
        => type.ToDisplayString() == interfaceName || type.AllInterfaces.Any(i => i.ToDisplayString() == interfaceName);
}
