using Microsoft.CodeAnalysis;
using SignWeave.Roslyn.Analysis;

namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// Locates controllers and hubs in a <see cref="Compilation"/> and resolves
/// the path each hub is mapped at in <c>Program.cs</c>.
/// </summary>
internal static class Discovery
{
    private const string ControllerBaseFullName = "Microsoft.AspNetCore.Mvc.ControllerBase";
    private const string ApiControllerAttributeFullName = "Microsoft.AspNetCore.Mvc.ApiControllerAttribute";
    private const string HubBaseFullName = "Microsoft.AspNetCore.SignalR.Hub";
    private const string HubReceiverAttributeFullName = "SignWeave.HubReceiverAttribute";

    public static DiscoveryResult Run(Compilation compilation)
    {
        var controllers = new List<INamedTypeSymbol>();
        var hubs = new List<INamedTypeSymbol>();

        foreach (var typeSymbol in EnumerateAllTypes(compilation))
        {
            if (IsController(typeSymbol))
                controllers.Add(typeSymbol);

            if (IsHub(typeSymbol))
                hubs.Add(typeSymbol);
        }

        var (hubRoutes, mappedHubs) = HubRouteDetector.DetectWithHubs(compilation);

        // A hub that a MapHub call maps is served wherever it is declared (#254): one of a
        // referenced project, whose source is at hand, is generated after the backend's own; one
        // that only metadata declares (a package, a DLL) cannot be read, and is named instead.
        var own = hubs.Select(h => h.ToDisplayString()).ToHashSet(StringComparer.Ordinal);
        var referenced = new List<INamedTypeSymbol>();
        var warnings = new List<SignWeave.Core.Diagnostics.SignWeaveDiagnostic>();
        foreach (var mapped in mappedHubs)
        {
            if (own.Contains(mapped.ToDisplayString()) || !IsHub(mapped))
                continue;
            if (mapped.DeclaringSyntaxReferences.IsEmpty)
                warnings.Add(BuildHubWithoutSourceDiagnostic(mapped));
            else
                referenced.Add(mapped);
        }

        var hubDiscoveries = hubs
            .OrderBy(h => h.ToDisplayString(), StringComparer.Ordinal)
            .Concat(referenced.OrderBy(h => h.ToDisplayString(), StringComparer.Ordinal))
            .Select(hub => new HubDiscovery(
                HubClass: hub,
                ReceiverInterface: ResolveReceiverInterface(hub),
                Route: hubRoutes.TryGetValue(hub.ToDisplayString(), out var route) ? route : null,
                DefaultPath: DefaultHubPath(hub)))
            .ToList();

        controllers = controllers
            .OrderBy(c => c.ToDisplayString(), StringComparer.Ordinal)
            .ToList();

        return new DiscoveryResult(controllers, hubDiscoveries) { Warnings = warnings };
    }

    private static SignWeave.Core.Diagnostics.SignWeaveDiagnostic BuildHubWithoutSourceDiagnostic(INamedTypeSymbol hub)
        => new(
            SignWeave.Core.Diagnostics.DiagnosticCatalog.HubWithoutSource,
            hub.Name,
            $"Hub '{hub.ToDisplayString()}' is mapped with MapHub, but it is declared in '{hub.ContainingAssembly.Name}', whose source is not part of the backend's "
            + "projects (a package or a DLL), so its methods and events cannot be read and no client has it. Reference the project that declares it "
            + "instead of its package or DLL, or call the hub with SignalR's own client.");

    private static IEnumerable<INamedTypeSymbol> EnumerateAllTypes(Compilation compilation)
    {
        // Only emit types declared in the compilation's own source assembly, not in
        // referenced metadata assemblies (e.g. ComponentHub from Blazor Server).
        foreach (var typeSymbol in EnumerateNamespace(compilation.GlobalNamespace))
        {
            if (SymbolEqualityComparer.Default.Equals(typeSymbol.ContainingAssembly, compilation.Assembly))
                yield return typeSymbol;
        }
    }

    private static IEnumerable<INamedTypeSymbol> EnumerateNamespace(INamespaceSymbol ns)
    {
        foreach (var member in ns.GetMembers())
        {
            if (member is INamespaceSymbol childNs)
            {
                foreach (var t in EnumerateNamespace(childNs))
                    yield return t;
            }
            else if (member is INamedTypeSymbol typeSymbol)
            {
                yield return typeSymbol;
                foreach (var nested in EnumerateNestedTypes(typeSymbol))
                    yield return nested;
            }
        }
    }

    private static IEnumerable<INamedTypeSymbol> EnumerateNestedTypes(INamedTypeSymbol typeSymbol)
    {
        foreach (var nested in typeSymbol.GetTypeMembers())
        {
            yield return nested;
            foreach (var deeper in EnumerateNestedTypes(nested))
                yield return deeper;
        }
    }

    private static bool IsController(INamedTypeSymbol type)
    {
        if (type.IsAbstract || type.TypeKind != TypeKind.Class)
            return false;

        // A generic class is no controller, as in MVC, which cannot create it: its actions are
        // those of the controllers derived from it (#47).
        for (var t = type; t is not null; t = t.ContainingType)
        {
            if (t.IsGenericType)
                return false;
        }

        // [ApiController] attribute (anywhere in inheritance chain).
        for (var t = (INamedTypeSymbol?)type; t is not null; t = t.BaseType)
        {
            foreach (var attr in t.GetAttributes())
            {
                if (attr.AttributeClass?.ToDisplayString() == ApiControllerAttributeFullName)
                    return true;
            }
        }

        // OR derives from ControllerBase.
        for (var t = type.BaseType; t is not null; t = t.BaseType)
        {
            if (t.ToDisplayString() == ControllerBaseFullName)
                return true;
        }

        return false;
    }

    private static bool IsHub(INamedTypeSymbol type)
    {
        if (type.IsAbstract || type.TypeKind != TypeKind.Class)
            return false;

        // Walk the inheritance chain looking for Microsoft.AspNetCore.SignalR.Hub.
        // Hub<T> derives from Hub, so this catches both shapes.
        for (var t = type.BaseType; t is not null; t = t.BaseType)
        {
            if (t.OriginalDefinition.ToDisplayString() == HubBaseFullName)
                return true;
        }

        return false;
    }

    private static INamedTypeSymbol? ResolveReceiverInterface(INamedTypeSymbol hub)
    {
        // Hub<TClient>: walk to the Hub<T> base and read the type argument.
        for (var t = hub.BaseType; t is not null; t = t.BaseType)
        {
            if (t.OriginalDefinition.ToDisplayString() == "Microsoft.AspNetCore.SignalR.Hub<T>")
            {
                if (t.TypeArguments.Length == 1
                    && t.TypeArguments[0] is INamedTypeSymbol receiver
                    && receiver.TypeKind == TypeKind.Interface)
                {
                    return receiver;
                }
            }
        }

        // Plain Hub with [HubReceiver(typeof(IFoo))], on the hub or a base class: the attribute is
        // inherited, and the most derived one counts (#63).
        for (var t = (INamedTypeSymbol?)hub; t is not null; t = t.BaseType)
        {
            foreach (var attr in t.GetAttributes())
            {
                if (attr.AttributeClass?.ToDisplayString() != HubReceiverAttributeFullName)
                    continue;

                if (attr.ConstructorArguments.Length == 1
                    && attr.ConstructorArguments[0].Value is INamedTypeSymbol receiver
                    && receiver.TypeKind == TypeKind.Interface)
                {
                    return receiver;
                }
            }
        }

        return null;
    }

    private static string DefaultHubPath(INamedTypeSymbol hub)
    {
        var name = hub.Name;
        if (name.EndsWith("Hub", StringComparison.Ordinal))
            name = name[..^"Hub".Length];
        return $"/hubs/{name.ToLowerInvariant()}";
    }
}

internal sealed record DiscoveryResult(
    IReadOnlyList<INamedTypeSymbol> Controllers,
    IReadOnlyList<HubDiscovery> Hubs)
{
    /// <summary>What discovery reports: a mapped hub whose source is not at hand (SW3010, #254).</summary>
    public IReadOnlyList<SignWeave.Core.Diagnostics.SignWeaveDiagnostic> Warnings { get; init; } = [];
}

/// <param name="HubClass">The hub.</param>
/// <param name="ReceiverInterface">Its receiver interface, if it has one.</param>
/// <param name="Route">Where a <c>MapHub</c> call maps it; null when no call is found.</param>
/// <param name="DefaultPath">The path assumed when no <c>MapHub</c> call is found: <c>/hubs/{name}</c>.</param>
internal sealed record HubDiscovery(
    INamedTypeSymbol HubClass,
    INamedTypeSymbol? ReceiverInterface,
    HubRoute? Route,
    string DefaultPath);
