using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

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

        var hubPaths = ResolveHubMapPaths(compilation);

        var hubDiscoveries = hubs
            .Select(hub => new HubDiscovery(
                HubClass: hub,
                ReceiverInterface: ResolveReceiverInterface(hub),
                MapPath: hubPaths.TryGetValue(hub.ToDisplayString(), out var path)
                    ? path
                    : DefaultHubPath(hub)))
            .OrderBy(h => h.HubClass.ToDisplayString(), StringComparer.Ordinal)
            .ToList();

        controllers = controllers
            .OrderBy(c => c.ToDisplayString(), StringComparer.Ordinal)
            .ToList();

        return new DiscoveryResult(controllers, hubDiscoveries);
    }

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

    private static IReadOnlyDictionary<string, string> ResolveHubMapPaths(Compilation compilation)
    {
        // Looks for `app.MapHub<HubType>("/path")` in any syntax tree and indexes by the
        // hub type's fully qualified name -> path string.
        var paths = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var tree in compilation.SyntaxTrees)
        {
            var model = compilation.GetSemanticModel(tree);
            foreach (var invocation in tree.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                if (invocation.Expression is not MemberAccessExpressionSyntax member
                    || member.Name is not GenericNameSyntax generic
                    || generic.Identifier.ValueText != "MapHub")
                {
                    continue;
                }

                if (generic.TypeArgumentList.Arguments.Count != 1)
                    continue;

                if (invocation.ArgumentList.Arguments.Count != 1
                    || invocation.ArgumentList.Arguments[0].Expression is not LiteralExpressionSyntax literal
                    || literal.Token.Value is not string path)
                {
                    continue;
                }

                var typeSyntax = generic.TypeArgumentList.Arguments[0];
                var typeSymbol = model.GetTypeInfo(typeSyntax).Type;
                if (typeSymbol is INamedTypeSymbol named)
                    paths[named.ToDisplayString()] = path;
            }
        }

        return paths;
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
    IReadOnlyList<HubDiscovery> Hubs);

internal sealed record HubDiscovery(
    INamedTypeSymbol HubClass,
    INamedTypeSymbol? ReceiverInterface,
    string MapPath);
