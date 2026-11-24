using Microsoft.CodeAnalysis;
using SignWeave.Config;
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
    private const string RequirementData = "Microsoft.AspNetCore.Authorization.IAuthorizationRequirementData";
    private const string AllowAnonymous = "Microsoft.AspNetCore.Authorization.IAllowAnonymous";

    /// <summary>
    /// The derived arms for <paramref name="action"/>, bodyless: 401 when authentication is
    /// required, plus 403 when an authorization requirement applies. Empty when nothing
    /// requires authentication or anonymous access is allowed anywhere.
    /// </summary>
    /// <remarks>
    /// Collects the effective metadata like MVC does: the action plus the controller and its
    /// base classes (the attributes are <c>Inherited = true</c>, <c>AllowMultiple = true</c>):
    /// every attribute that implements <c>IAuthorizeData</c>, whether or not it derives from
    /// <c>AuthorizeAttribute</c>, or <c>IAuthorizationRequirementData</c>.
    /// Policies are not resolved, so a named policy that only requires an authenticated user
    /// still yields 403 — a declared arm that never occurs is harmless; a missing one is not.
    /// A fallback policy and a <c>RequireAuthorization()</c> convention on the controllers are no
    /// attributes; the caller passes what they require.
    /// </remarks>
    /// <param name="action">The action.</param>
    /// <param name="controller">Its controller.</param>
    /// <param name="fallback">
    /// What the app's fallback policy requires (ADR 0032). It guards an operation without
    /// authorization metadata, so it counts only when neither an attribute nor
    /// <paramref name="controllers"/> gives the operation any.
    /// </param>
    /// <param name="controllers">
    /// What <c>MapControllers().RequireAuthorization(…)</c> requires (ADR 0032). It is metadata
    /// of every controller endpoint and is evaluated together with the operation's attributes.
    /// </param>
    public static IReadOnlyList<RestResponse> Derive(
        IMethodSymbol action,
        INamedTypeSymbol controller,
        RequiredAuthorization fallback = RequiredAuthorization.None,
        RequiredAuthorization controllers = RequiredAuthorization.None)
    {
        var attributes = InheritedAttributes.Of(action)
            .Concat(ClassChain(controller).SelectMany(c => c.GetAttributes()))
            .ToList();

        // Anonymous access wins over everything, also over the app-wide settings.
        if (attributes.Any(a => Implements(a.AttributeClass, AllowAnonymous)))
            return [];

        // An attribute that carries its requirements itself (IAuthorizationRequirementData,
        // ASP.NET Core 8) is authorization metadata like [Authorize] with a policy (#119): the
        // middleware challenges nobody and forbids a caller that fails the requirement.
        var authorize = attributes
            .Where(a => Implements(a.AttributeClass, AuthorizeData) || Implements(a.AttributeClass, RequirementData))
            .ToList();
        var required = authorize.Count == 0
            ? RequiredAuthorization.None
            : authorize.Any(HasRequirement) ? RequiredAuthorization.Policy : RequiredAuthorization.Authenticated;
        if (controllers > required)
            required = controllers;
        if (authorize.Count == 0 && controllers == RequiredAuthorization.None)
            required = fallback;

        return required switch
        {
            RequiredAuthorization.Policy => [new RestResponse { StatusCode = 401 }, new RestResponse { StatusCode = 403 }],
            RequiredAuthorization.Authenticated => [new RestResponse { StatusCode = 401 }],
            _ => [],
        };
    }

    /// <summary>
    /// A requirement beyond "is authenticated": a policy, a role set, or any attribute other
    /// than <c>AuthorizeAttribute</c> itself: a subclass, which typically sets <c>Policy</c> in
    /// its constructor, another implementation of <c>IAuthorizeData</c>, whose properties are
    /// what its code returns, and an attribute that carries requirements
    /// (<c>IAuthorizationRequirementData</c>). <c>AuthenticationSchemes</c> alone is not one.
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
