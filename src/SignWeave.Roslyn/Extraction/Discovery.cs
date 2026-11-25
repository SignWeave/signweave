using Microsoft.CodeAnalysis;
using SignWeave.Roslyn.Analysis;

namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// Locates controllers and hubs in a <see cref="Compilation"/> and resolves
/// the path each hub is mapped at in <c>Program.cs</c>.
/// </summary>
internal static class Discovery
{
    private const string ControllerAttributeFullName = "Microsoft.AspNetCore.Mvc.ControllerAttribute";
    private const string NonControllerAttributeFullName = "Microsoft.AspNetCore.Mvc.NonControllerAttribute";
    private const string ApiControllerAttributeFullName = "Microsoft.AspNetCore.Mvc.ApiControllerAttribute";
    private const string HubBaseFullName = "Microsoft.AspNetCore.SignalR.Hub";
    private const string HubReceiverAttributeFullName = "SignWeave.HubReceiverAttribute";

    public static DiscoveryResult Run(Compilation compilation, IReadOnlySet<IAssemblySymbol>? ownedAssemblies = null)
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

        var (referencedControllers, partsChanged) = ReferencedControllers(compilation, ownedAssemblies, warnings);
        controllers = controllers
            .OrderBy(c => c.ToDisplayString(), StringComparer.Ordinal)
            .Concat(referencedControllers)
            .ToList();

        return new DiscoveryResult(controllers, hubDiscoveries) { Warnings = warnings, PartsNotRead = partsChanged ? referencedControllers : [] };
    }

    /// <summary>
    /// The controllers ASP.NET Core serves from the backend's references (#259): its default
    /// application parts are the entry assembly and the referenced assemblies that reference MVC,
    /// as <c>ReferencedControllersTests</c> pins for a hosted backend. A public controller of a
    /// referenced project, whose source is at hand, is a controller of the client, after the
    /// backend's own; one that only metadata declares (a package, a DLL) is SW2032. Application
    /// parts changed in code (<c>ConfigureApplicationPartManager</c>) are not read, which SW2033
    /// says for each controller that a target generates all the same (<see cref="BuildPartsNotReadDiagnostic"/>).
    /// </summary>
    private static (IReadOnlyList<INamedTypeSymbol> WithSource, bool PartsChanged) ReferencedControllers(
        Compilation compilation, IReadOnlySet<IAssemblySymbol>? ownedAssemblies, List<SignWeave.Core.Diagnostics.SignWeaveDiagnostic> warnings)
    {
        var withSource = new List<INamedTypeSymbol>();
        foreach (var reference in compilation.References)
        {
            if (compilation.GetAssemblyOrModuleSymbol(reference) is not IAssemblySymbol assembly
                || SymbolEqualityComparer.Default.Equals(assembly, compilation.Assembly)
                || IsFramework(reference)
                || !ReferencesMvc(assembly))
                continue;

            var owned = ownedAssemblies?.Contains(assembly) ?? false;
            foreach (var type in EnumerateNamespace(assembly.GlobalNamespace))
            {
                if (type.DeclaredAccessibility != Accessibility.Public || !IsController(type))
                    continue;
                if (owned && !type.DeclaringSyntaxReferences.IsEmpty)
                    withSource.Add(type);
                else
                    warnings.Add(BuildControllerWithoutSourceDiagnostic(type));
            }
        }

        withSource = withSource.OrderBy(c => c.ToDisplayString(), StringComparer.Ordinal).ToList();
        return (withSource, withSource.Count > 0 && ChangesApplicationParts(compilation));
    }

    /// <summary>Whether a reference is an assembly of the shared framework (a reference pack, or the runtime's), which declares no controller of the backend.</summary>
    private static bool IsFramework(MetadataReference reference)
        => reference is PortableExecutableReference { FilePath: { } path }
           && (path.Contains("Microsoft.AspNetCore.App", StringComparison.OrdinalIgnoreCase) || path.Contains("Microsoft.NETCore.App", StringComparison.OrdinalIgnoreCase));

    /// <summary>Whether an assembly references MVC, which is what makes it a default application part.</summary>
    private static bool ReferencesMvc(IAssemblySymbol assembly)
        => assembly.Modules.Any(m => m.ReferencedAssemblies.Any(a => a.Name.StartsWith("Microsoft.AspNetCore.Mvc", StringComparison.Ordinal)));

    /// <summary>Whether the backend's source calls <c>ConfigureApplicationPartManager</c>, whose changes are not read.</summary>
    private static bool ChangesApplicationParts(Compilation compilation)
        => compilation.SyntaxTrees.Any(tree => tree.GetText().ToString().Contains("ConfigureApplicationPartManager", StringComparison.Ordinal)
            && tree.GetRoot().DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>().Any(call => call.Expression switch
            {
                Microsoft.CodeAnalysis.CSharp.Syntax.MemberAccessExpressionSyntax member => member.Name.Identifier.Text == "ConfigureApplicationPartManager",
                Microsoft.CodeAnalysis.CSharp.Syntax.IdentifierNameSyntax name => name.Identifier.Text == "ConfigureApplicationPartManager",
                _ => false,
            }));

    private static SignWeave.Core.Diagnostics.SignWeaveDiagnostic BuildControllerWithoutSourceDiagnostic(INamedTypeSymbol controller)
        => new(
            SignWeave.Core.Diagnostics.DiagnosticCatalog.ControllerWithoutSource,
            controller.ToDisplayString(),
            $"Controller '{controller.ToDisplayString()}' is declared in '{controller.ContainingAssembly.Name}', which references MVC, so ASP.NET Core serves it as an application part by default; "
            + "its source is not part of the backend's projects (a package or a DLL), so no client has it. Reference the project that declares it instead of its "
            + "package or DLL, or call it with an HTTP client of your own; accept the warning in a baseline where the application removes the part.");


    /// <summary>SW2033 for the generated controllers of one referenced project; the pattern of the exclude is their common namespace.</summary>
    public static SignWeave.Core.Diagnostics.SignWeaveDiagnostic BuildPartsNotReadDiagnostic(IAssemblySymbol project, IReadOnlyList<INamedTypeSymbol> controllers)
    {
        var namespaces = controllers.Select(c => c.ContainingNamespace.ToDisplayString().Split('.')).ToList();
        var common = namespaces[0].TakeWhile((part, i) => namespaces.All(n => n.Length > i && n[i] == part)).ToList();
        var pattern = common.Count == 0 || controllers[0].ContainingNamespace.IsGlobalNamespace ? "**" : string.Join('.', common) + ".**";
        return new(
            SignWeave.Core.Diagnostics.DiagnosticCatalog.ApplicationPartsNotRead,
            project.Name,
            $"The backend changes its application parts with ConfigureApplicationPartManager, which is not read, and the controllers of the referenced project '{project.Name}' "
            + $"are generated as ASP.NET Core serves them by default: {string.Join(", ", controllers.Select(c => c.ToDisplayString()).Order(StringComparer.Ordinal))}. "
            + $"If the application removes the project's part, leave them out with the target's exclude (\"{pattern}\"); otherwise accept the warning in a baseline.");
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

        // MVC's ControllerFeatureProvider (#259, pinned by ControllerDiscoveryTests against a
        // hosted backend): a public top-level class, no [NonController] on it or a base class, and
        // a name that ends with "Controller" or a [Controller] on it or a base class, which
        // ControllerBase has and [ApiController] is one of.
        if (type.DeclaredAccessibility != Accessibility.Public || type.ContainingType is not null)
            return false;

        var marked = type.Name.EndsWith("Controller", StringComparison.OrdinalIgnoreCase);
        for (var t = (INamedTypeSymbol?)type; t is not null; t = t.BaseType)
        {
            foreach (var attr in t.GetAttributes())
            {
                for (var a = attr.AttributeClass; a is not null; a = a.BaseType)
                {
                    var name = a.ToDisplayString();
                    if (name == NonControllerAttributeFullName)
                        return false;
                    if (name is ControllerAttributeFullName or ApiControllerAttributeFullName)
                        marked = true;
                }
            }
        }

        return marked;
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
    /// <summary>What discovery reports: a mapped hub whose source is not at hand (SW3010, #254), a served controller whose source is not (SW2032, #259).</summary>
    public IReadOnlyList<SignWeave.Core.Diagnostics.SignWeaveDiagnostic> Warnings { get; init; } = [];

    /// <summary>
    /// The controllers of referenced projects whose generation rests on the default application
    /// parts although the backend changes its parts in code (#259): SW2033 for each that the
    /// target generates.
    /// </summary>
    public IReadOnlyList<INamedTypeSymbol> PartsNotRead { get; init; } = [];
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
