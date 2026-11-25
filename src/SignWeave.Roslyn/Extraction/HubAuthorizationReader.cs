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
    private const string AuthorizeAttribute = "Microsoft.AspNetCore.Authorization.AuthorizeAttribute";
    private const string AuthorizeData = "Microsoft.AspNetCore.Authorization.IAuthorizeData";
    private const string RequirementData = "Microsoft.AspNetCore.Authorization.IAuthorizationRequirementData";
    private const string AllowAnonymous = "Microsoft.AspNetCore.Authorization.IAllowAnonymous";

    public static HubContract Apply(HubContract hub, HubDiscovery discovery, RequiredAuthorization fallback)
    {
        var classAttributes = ClassChain(discovery.HubClass).SelectMany(c => c.GetAttributes()).ToList();
        var classAnonymous = classAttributes.Any(a => Implements(a.AttributeClass, AllowAnonymous));

        var connecting = classAnonymous ? null : Of(classAttributes) ?? fallback switch
        {
            RequiredAuthorization.Authenticated => new HubAuthorization(),
            RequiredAuthorization.Policy => new HubAuthorization { Requirements = ["the fallback policy"] },
            _ => null,
        };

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
                return own.Any(a => Implements(a.AttributeClass, AllowAnonymous)) || classAnonymous
                    ? m
                    : m with { Authorization = Of([.. classAttributes, .. own]) };
            }).ToList(),
        };
    }

    /// <summary>What the attributes require; null where none is an authorization attribute.</summary>
    private static HubAuthorization? Of(IReadOnlyList<AttributeData> attributes)
    {
        var authorize = attributes
            .Where(a => Implements(a.AttributeClass, AuthorizeData) || Implements(a.AttributeClass, RequirementData))
            .ToList();
        if (authorize.Count == 0)
            return null;

        return new HubAuthorization { Requirements = authorize.SelectMany(Requirements).Distinct(StringComparer.Ordinal).ToList() };
    }

    private static IEnumerable<string> Requirements(AttributeData attribute)
    {
        if (attribute.AttributeClass?.ToDisplayString() != AuthorizeAttribute)
        {
            // A subclass, another implementation of IAuthorizeData, or an attribute that carries
            // its requirements: what it requires is what its code says.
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

        if (!string.IsNullOrEmpty(policy))
            yield return $"the policy \"{policy}\"";

        if (attribute.NamedArguments.FirstOrDefault(n => n.Key == "Roles").Value.Value is string roles
            && roles.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) is { Length: > 0 } names)
        {
            yield return names.Length == 1
                ? $"the role \"{names[0]}\""
                : "one of the roles " + string.Join(", ", names.Select(n => $"\"{n}\""));
        }
    }

    private static bool Implements(INamedTypeSymbol? type, string interfaceName)
        => type is not null && type.AllInterfaces.Any(i => i.ToDisplayString() == interfaceName);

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
