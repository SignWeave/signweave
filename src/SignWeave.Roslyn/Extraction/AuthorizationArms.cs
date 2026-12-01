using Microsoft.CodeAnalysis;
using SignWeave.Config;
using SignWeave.Core.IR;
using SignWeave.Roslyn.Analysis;

namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// The authorization of a REST operation, and the response arms the authentication/authorization
/// middleware produces from it before an action runs (ADR 0018). ASP.NET's policy evaluator
/// challenges (401) when authentication fails and forbids (403) when an authenticated caller
/// fails a requirement beyond "is authenticated".
/// </summary>
/// <remarks>
/// <see cref="Of"/> makes the one decision, <see cref="Arms"/> derives the arms from it, so the
/// operation's <see cref="RestOperation.Authorization"/> and its derived arms cannot disagree
/// (#266): an operation is anonymous exactly when no 401 arm is derived for it.
/// </remarks>
internal static class AuthorizationArms
{
    /// <summary>The requirement a <c>MapControllers().RequireAuthorization(…)</c> with a policy adds.</summary>
    public const string ControllersPolicy = "the policy of the controllers' RequireAuthorization";

    /// <summary>The requirement a fallback policy with more than an authenticated user adds.</summary>
    public const string FallbackPolicy = "the fallback policy";

    /// <summary>The requirement a global <c>AuthorizeFilter</c> with a policy adds (#266).</summary>
    public const string FiltersPolicy = "the policy of the global AuthorizeFilter";

    /// <summary>The requirement a fallback policy adds that is set but cannot be read (<c>SW2009</c>, #266).</summary>
    public const string UnreadableFallback = "the fallback policy, which could not be read";

    /// <summary>
    /// The requirement that authorization of every controller adds which is set but cannot be read
    /// (<c>SW2009</c>, #266): a <c>RequireAuthorization(…)</c> on the controllers or their route
    /// group, a route group that cannot be followed, or a global <c>AuthorizeFilter</c>.
    /// </summary>
    public const string UnreadableControllers = "the authorization of every controller, which could not be read";

    /// <summary>
    /// What calling <paramref name="action"/> requires; null where it requires nothing, or
    /// anonymous access is allowed anywhere.
    /// </summary>
    /// <remarks>
    /// Collects the effective metadata like MVC does: the action plus the controller and its
    /// base classes (the attributes are <c>Inherited = true</c>, <c>AllowMultiple = true</c>):
    /// every attribute that implements <c>IAuthorizeData</c>, whether or not it derives from
    /// <c>AuthorizeAttribute</c>, or <c>IAuthorizationRequirementData</c>.
    /// Policies are not resolved, so a named policy that only requires an authenticated user
    /// still is a requirement, and yields 403: a declared arm that never occurs is harmless; a
    /// missing one is not. A fallback policy and a <c>RequireAuthorization()</c> convention on the
    /// controllers are no attributes; the caller passes what they require.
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
    /// <param name="filters">
    /// What the <c>AuthorizeFilter</c>s among MVC's global filters require (#266). MVC evaluates
    /// them for every action without <c>[AllowAnonymous]</c>, their policy combined with the
    /// action's attributes; they are no endpoint metadata, so the fallback policy still applies.
    /// </param>
    /// <param name="unreadable">
    /// The settings that are set but cannot be read (<c>SW2009</c>, #266). Each is a policy of
    /// unknown content where it applies: 401 and 403, as a readable policy with a requirement gives,
    /// so an operation the server answers 401 for is not taken as anonymous.
    /// </param>
    public static Authorization? Of(
        IMethodSymbol action,
        INamedTypeSymbol controller,
        RequiredAuthorization fallback = RequiredAuthorization.None,
        RequiredAuthorization controllers = RequiredAuthorization.None,
        RequiredAuthorization filters = RequiredAuthorization.None,
        UnreadableAuthorization unreadable = UnreadableAuthorization.None)
    {
        var attributes = InheritedAttributes.Of(action)
            .Concat(ClassChain(controller).SelectMany(c => c.GetAttributes()))
            .ToList();

        // Anonymous access wins over everything, also over the app-wide settings.
        if (AuthorizationAttributes.AllowAnonymous(attributes))
            return null;

        var own = AuthorizationAttributes.Of(attributes);
        // The fallback policy guards an endpoint without authorization metadata, which a
        // convention on the controllers is and a filter is not. A convention that cannot be read
        // is metadata all the same.
        var convention = controllers != RequiredAuthorization.None || unreadable.HasFlag(UnreadableAuthorization.Conventions);
        var guards = new[]
        {
            own,
            controllers == RequiredAuthorization.None ? null : Required(controllers, ControllersPolicy),
            unreadable.HasFlag(UnreadableAuthorization.Conventions) ? Unknown(UnreadableControllers) : null,
            own is null && !convention
                ? unreadable.HasFlag(UnreadableAuthorization.Fallback) ? Unknown(UnreadableFallback) : Required(fallback, FallbackPolicy)
                : null,
            Required(filters, FiltersPolicy),
            unreadable.HasFlag(UnreadableAuthorization.Filters) ? Unknown(UnreadableControllers) : null,
        };
        if (guards.All(g => g is null))
            return null;

        // Evaluated together: the requirements of each.
        return new Authorization { Requirements = guards.SelectMany(g => g?.Requirements ?? []).Distinct(StringComparer.Ordinal).ToList() };
    }

    /// <summary>What an app-wide setting requires, with <paramref name="policy"/> as the words of a policy.</summary>
    public static Authorization? Required(RequiredAuthorization setting, string policy) => setting switch
    {
        RequiredAuthorization.Authenticated => new Authorization(),
        RequiredAuthorization.Policy => new Authorization { Requirements = [policy] },
        _ => null,
    };

    /// <summary>A policy of unknown content (<c>SW2009</c>): what it requires beyond an authenticated user is not known, so it may forbid.</summary>
    private static Authorization Unknown(string policy) => new() { Requirements = [policy] };

    /// <summary>
    /// The derived arms, bodyless: 401 where the operation requires anything, plus 403 where it
    /// has a requirement beyond an authenticated user. None for an anonymous operation.
    /// </summary>
    public static IReadOnlyList<RestResponse> Arms(Authorization? authorization) => authorization switch
    {
        null => [],
        { Requirements.Count: > 0 } => [new RestResponse { StatusCode = 401 }, new RestResponse { StatusCode = 403 }],
        _ => [new RestResponse { StatusCode = 401 }],
    };

    private static IEnumerable<INamedTypeSymbol> ClassChain(INamedTypeSymbol controller)
    {
        for (var current = controller; current is { SpecialType: not SpecialType.System_Object }; current = current.BaseType)
            yield return current;
    }
}

/// <summary>
/// The authorization attributes as the middleware reads them, for operations and hubs alike
/// (ADR 0018): <c>IAuthorizeData</c> and <c>IAuthorizationRequirementData</c>, whatever class
/// implements them, and <c>IAllowAnonymous</c>.
/// </summary>
internal static class AuthorizationAttributes
{
    private const string AuthorizeAttribute = "Microsoft.AspNetCore.Authorization.AuthorizeAttribute";
    private const string AuthorizeData = "Microsoft.AspNetCore.Authorization.IAuthorizeData";
    private const string RequirementData = "Microsoft.AspNetCore.Authorization.IAuthorizationRequirementData";
    private const string AllowAnonymousData = "Microsoft.AspNetCore.Authorization.IAllowAnonymous";

    /// <summary>Whether one of the attributes allows anonymous access.</summary>
    public static bool AllowAnonymous(IEnumerable<AttributeData> attributes)
        => attributes.Any(a => Implements(a.AttributeClass, AllowAnonymousData));

    /// <summary>What the attributes require; null where none is an authorization attribute.</summary>
    public static Authorization? Of(IEnumerable<AttributeData> attributes)
    {
        // An attribute that carries its requirements itself (IAuthorizationRequirementData,
        // ASP.NET Core 8) is authorization metadata like [Authorize] with a policy (#119): the
        // middleware challenges nobody and forbids a caller that fails the requirement.
        var authorize = attributes
            .Where(a => Implements(a.AttributeClass, AuthorizeData) || Implements(a.AttributeClass, RequirementData))
            .ToList();
        if (authorize.Count == 0)
            return null;

        return new Authorization { Requirements = authorize.SelectMany(Requirements).Distinct(StringComparer.Ordinal).ToList() };
    }

    /// <summary>
    /// The requirements of an attribute beyond "is authenticated", in words: a policy, a role
    /// set, or any attribute other than <c>AuthorizeAttribute</c> itself: a subclass, which
    /// typically sets <c>Policy</c> in its constructor, another implementation of
    /// <c>IAuthorizeData</c>, whose properties are what its code returns, and an attribute that
    /// carries requirements (<c>IAuthorizationRequirementData</c>). <c>AuthenticationSchemes</c>
    /// alone is none.
    /// </summary>
    private static IEnumerable<string> Requirements(AttributeData attribute)
    {
        if (attribute.AttributeClass?.ToDisplayString() != AuthorizeAttribute)
        {
            // What it requires is what its code says.
            var name = attribute.AttributeClass!.Name;
            yield return "[" + (name.EndsWith("Attribute", StringComparison.Ordinal) ? name[..^"Attribute".Length] : name) + "]";
            yield break;
        }

        var policy = attribute.ConstructorArguments is [{ Value: string positional }] ? positional : null;
        foreach (var named in attribute.NamedArguments)
        {
            if (named.Key == "Policy" && named.Value.Value is string value)
                policy = value;
        }

        // White space is no policy: ASP.NET Core tests it with IsNullOrWhiteSpace.
        if (!string.IsNullOrWhiteSpace(policy))
            yield return $"the policy \"{policy}\"";

        if (attribute.NamedArguments.FirstOrDefault(n => n.Key == "Roles").Value.Value is string { Length: > 0 } roles)
        {
            var names = roles.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            yield return names.Length switch
            {
                1 => $"the role \"{names[0]}\"",
                > 1 => "one of the roles " + string.Join(", ", names.Select(n => $"\"{n}\"")),
                // A role set without a role is a requirement too: the framework refuses it.
                _ => $"the roles \"{roles}\"",
            };
        }
    }

    private static bool Implements(INamedTypeSymbol? type, string interfaceName)
        => type is not null && type.AllInterfaces.Any(i => i.ToDisplayString() == interfaceName);
}
