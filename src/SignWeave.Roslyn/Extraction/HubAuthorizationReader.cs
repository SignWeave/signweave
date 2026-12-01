using Microsoft.CodeAnalysis;
using SignWeave.Config;
using SignWeave.Core.IR;

namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// Reads the effective authorization of a hub and of its methods (#46, ADR 0018 addendum), as
/// SignalR applies it (<c>HubAuthorizationPremiseTests</c>):
/// <list type="bullet">
///   <item><b>Connecting:</b> the endpoint's metadata, which are the attributes of the hub class
///   and its base classes (<c>Inherited = true</c>); without any, the app's fallback policy.
///   <c>[AllowAnonymous]</c> on the class wins over both. A caller that fails it gets no
///   connection: the negotiation is answered 401, or 403.</item>
///   <item><b>Invoking:</b> the attributes of the method and of the hub's classes, checked per
///   invocation; <c>[AllowAnonymous]</c> on the method skips that check, but does not open the
///   hub to a caller who cannot connect. The fallback policy guards the endpoint only.</item>
/// </list>
/// The attributes are collected as for a REST operation (ADR 0018): <c>IAuthorizeData</c> and
/// <c>IAuthorizationRequirementData</c>, whatever class implements them.
/// </summary>
internal static class HubAuthorizationReader
{
    public static HubContract Apply(HubContract hub, HubDiscovery discovery, RequiredAuthorization fallback)
    {
        var classAttributes = ClassChain(discovery.HubClass).SelectMany(c => c.GetAttributes()).ToList();
        var classAnonymous = AuthorizationAttributes.AllowAnonymous(classAttributes);

        var connecting = classAnonymous ? null : AuthorizationAttributes.Of(classAttributes) ?? AuthorizationArms.Required(fallback, AuthorizationArms.FallbackPolicy);

        var methods = HubExtractor.InvocableMethods(discovery.HubClass)
            .GroupBy(HubExtractor.InvocationName, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        return hub with
        {
            Authorization = connecting,
            ServerMethods = hub.ServerMethods.Select(m =>
            {
                if (!methods.TryGetValue(m.InvocationName ?? m.Name, out var symbol))
                    return m;
                var own = InheritedAttributes.Of(symbol).ToList();
                return AuthorizationAttributes.AllowAnonymous(own) || classAnonymous
                    ? m
                    : m with { Authorization = AuthorizationAttributes.Of([.. classAttributes, .. own]) };
            }).ToList(),
        };
    }

    private static IEnumerable<INamedTypeSymbol> ClassChain(INamedTypeSymbol hub)
    {
        for (var current = hub; current is { SpecialType: not SpecialType.System_Object }; current = current.BaseType)
        {
            if (current.OriginalDefinition.ToDisplayString() is "Microsoft.AspNetCore.SignalR.Hub" or "Microsoft.AspNetCore.SignalR.Hub<T>")
                yield break;
            yield return current;
        }
    }
}
