using Microsoft.CodeAnalysis;
using SignWeave.Core.IR;

namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// Derives the response arms the authentication/authorization middleware produces before an
/// action runs (ADR 0018). ASP.NET's policy evaluator challenges (401) when authentication
/// fails and forbids (403) when an authenticated caller fails a requirement beyond "is
/// authenticated".
/// </summary>
internal static class AuthorizationArms
{
    private const string AuthorizeAttribute = "Microsoft.AspNetCore.Authorization.AuthorizeAttribute";
    private const string AuthorizeData = "Microsoft.AspNetCore.Authorization.IAuthorizeData";
    private const string AllowAnonymous = "Microsoft.AspNetCore.Authorization.IAllowAnonymous";

    /// <summary>
    /// The derived arms for <paramref name="action"/>, bodyless: 401 when authentication is
    /// required, plus 403 when an authorization requirement applies. Empty when nothing
    /// requires authentication or anonymous access is allowed anywhere.
    /// </summary>
    /// <remarks>
    /// Collects the effective metadata like MVC does: the action plus the controller and its
    /// base classes (the attributes are <c>Inherited = true</c>, <c>AllowMultiple = true</c>).
    /// Policies are not resolved, so a named policy that only requires an authenticated user
    /// still yields 403 — a declared arm that never occurs is harmless; a missing one is not.
    /// A global FallbackPolicy or <c>RequireAuthorization()</c> convention is invisible here.
    /// </remarks>
    public static IReadOnlyList<RestResponse> Derive(IMethodSymbol action, INamedTypeSymbol controller)
    {
        var attributes = action.GetAttributes()
            .Concat(ClassChain(controller).SelectMany(c => c.GetAttributes()))
            .ToList();

        if (attributes.Any(a => Implements(a.AttributeClass, AllowAnonymous)))
            return [];

        var authorize = attributes.Where(a => Implements(a.AttributeClass, AuthorizeData)).ToList();
        if (authorize.Count == 0)
            return [];

        return authorize.Any(HasRequirement)
            ? [new RestResponse { StatusCode = 401 }, new RestResponse { StatusCode = 403 }]
            : [new RestResponse { StatusCode = 401 }];
    }

    /// <summary>
    /// A requirement beyond "is authenticated": a policy, a role set, or any authorize-data
    /// attribute other than <c>AuthorizeAttribute</c> itself — custom subclasses typically set
    /// <c>Policy</c> in their constructor. <c>AuthenticationSchemes</c> alone is not one.
    /// </summary>
    private static bool HasRequirement(AttributeData attribute)
    {
        if (attribute.AttributeClass?.ToDisplayString() != AuthorizeAttribute)
            return true;

        if (attribute.ConstructorArguments is [{ Value: string policy }] && policy.Length > 0)
            return true;

        return attribute.NamedArguments.Any(n =>
            n.Key is "Policy" or "Roles" && n.Value.Value is string value && value.Length > 0);
    }

    private static bool Implements(INamedTypeSymbol? type, string interfaceName)
        => type is not null && type.AllInterfaces.Any(i => i.ToDisplayString() == interfaceName);

    private static IEnumerable<INamedTypeSymbol> ClassChain(INamedTypeSymbol controller)
    {
        for (var current = controller; current is { SpecialType: not SpecialType.System_Object }; current = current.BaseType)
            yield return current;
    }
}
