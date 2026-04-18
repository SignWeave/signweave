using Microsoft.CodeAnalysis;
using SignWeave.Core.IR;
using SignWeave.Roslyn.Analysis;

namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// Maps a <see cref="HubDiscovery"/> to a <see cref="HubContract"/>: hub class
/// → ServerMethods (public methods declared on the hub itself), and optional
/// receiver interface → ReceiverMethods (every interface method).
/// </summary>
internal static class HubExtractor
{
    public static HubContract? Extract(HubDiscovery discovery, TypeRegistry registry, FilterContext filter)
    {
        // Apply filter: skip excluded hubs entirely.
        var decision = filter.Resolve(discovery.HubClass);
        if (!decision.IsIncluded)
            return null;

        // If [ClientRename] is set, use it verbatim; otherwise strip "Hub" suffix.
        var name = decision.RenamedTo
            ?? (discovery.HubClass.Name.EndsWith("Hub", StringComparison.Ordinal)
                ? discovery.HubClass.Name[..^"Hub".Length]
                : discovery.HubClass.Name);

        var serverMethods = ExtractServerMethods(discovery.HubClass, registry);
        var receiverMethods = discovery.ReceiverInterface is null
            ? Array.Empty<HubMethod>()
            : ExtractReceiverMethods(discovery.ReceiverInterface, registry);

        TypeRef? receiverInterfaceRef = discovery.ReceiverInterface is null
            ? null
            : TypeRefBuilder.Build(discovery.ReceiverInterface, registry);

        return new HubContract
        {
            Name = name,
            RoutePath = discovery.MapPath,
            ServerMethods = serverMethods,
            ReceiverMethods = receiverMethods,
            ReceiverInterface = receiverInterfaceRef,
            Filter = filter.ToMetadata(decision),
        };
    }

    private static IReadOnlyList<HubMethod> ExtractServerMethods(INamedTypeSymbol hub, TypeRegistry registry)
    {
        var methods = new List<HubMethod>();
        foreach (var member in hub.GetMembers().OfType<IMethodSymbol>())
        {
            if (member.MethodKind != MethodKind.Ordinary)
                continue;
            if (member.IsStatic || member.DeclaredAccessibility != Accessibility.Public)
                continue;
            // Only methods declared on this hub class — not inherited from Hub<T>.
            if (!SymbolEqualityComparer.Default.Equals(member.ContainingType, hub))
                continue;

            methods.Add(BuildHubMethod(member, registry));
        }

        return methods.OrderBy(m => m.Name, StringComparer.Ordinal).ToList();
    }

    private static IReadOnlyList<HubMethod> ExtractReceiverMethods(INamedTypeSymbol receiverInterface, TypeRegistry registry)
    {
        var methods = new List<HubMethod>();
        foreach (var member in receiverInterface.GetMembers().OfType<IMethodSymbol>())
        {
            if (member.MethodKind != MethodKind.Ordinary)
                continue;

            methods.Add(BuildHubMethod(member, registry, forceVoidReturn: true));
        }

        return methods.OrderBy(m => m.Name, StringComparer.Ordinal).ToList();
    }

    private static HubMethod BuildHubMethod(IMethodSymbol method, TypeRegistry registry, bool forceVoidReturn = false)
    {
        var parameters = new List<HubParameter>();
        foreach (var param in method.Parameters)
        {
            if (ServerOnlyFilter.IsServerOnly(param))
                continue;

            parameters.Add(new HubParameter
            {
                Name = param.Name,
                Type = TypeRefBuilder.Build(param.Type, registry),
                IsNullable = NullabilityAnalyzer.IsNullable(param),
                IsRequired = NullabilityAnalyzer.IsRequired(param),
            });
        }

        TypeRef? returnRef = null;
        if (!forceVoidReturn)
        {
            var unwrapped = UnwrapTaskLike(method.ReturnType);
            if (unwrapped is not null)
                returnRef = TypeRefBuilder.Build(unwrapped, registry);
        }

        return new HubMethod
        {
            Name = method.Name,
            Parameters = parameters,
            ReturnType = returnRef,
            IsStreaming = false,
            XmlDoc = XmlDocReader.GetSummary(method),
            Filter = FilterMetadata.Empty,
        };
    }

    private static ITypeSymbol? UnwrapTaskLike(ITypeSymbol type)
    {
        if (type is INamedTypeSymbol named)
        {
            var openName = named.OriginalDefinition.ToDisplayString();
            if (openName is "System.Threading.Tasks.Task<TResult>" or "System.Threading.Tasks.ValueTask<TResult>"
                && named.TypeArguments.Length == 1)
            {
                return named.TypeArguments[0];
            }

            if (openName is "System.Threading.Tasks.Task" or "System.Threading.Tasks.ValueTask")
                return null;

            if (named.SpecialType == SpecialType.System_Void)
                return null;
        }

        return type;
    }
}
