using Microsoft.CodeAnalysis;
using SignWeave.Core.Diagnostics;
using SignWeave.Roslyn.Analysis;

namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// Reports a SignWeave attribute that stands where it never has an effect (#56, SW4005), so
/// that none is ignored in silence. The attributes may stand on any type, method or property;
/// what they mean there:
/// <list type="bullet">
///   <item>a controller, a hub, a record, a class, a struct, an enum: the name of the client or
///   of the emitted type;</item>
///   <item>an action, a hub method, a method of a receiver interface: the name of the client's
///   method or subscription;</item>
///   <item>a property of an emitted type: the member's name in a client that has names of its
///   own (<c>TypeGraphWalker</c> applies it, or reports SW4004);</item>
///   <item>anything else: nothing. That is an interface, a method that is no action and no hub
///   method, and a property that is no member of an emitted type.</item>
/// </list>
/// </summary>
/// <remarks>
/// Runs after the extractors, which tell the <see cref="FilterContext"/> what they asked about.
/// A type nothing references is not emitted and is not looked at: an attribute on it or on its
/// properties is unused, not wrong. The same holds for the members of a type that is excluded
/// for this target.
/// </remarks>
internal static class AttributeEffects
{
    public static void Check(
        IEnumerable<IAssemblySymbol> assemblies, FilterContext filter, DiscoveryResult discovery, List<SignWeaveDiagnostic> warnings)
    {
        // The receiver interface of an excluded hub is excluded with it.
        var excluded = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        foreach (var hub in discovery.Hubs)
        {
            if (hub.ReceiverInterface is { } receiver && filter.InclusionOf(hub.HubClass) == false)
                excluded.Add(receiver.OriginalDefinition);
        }

        foreach (var type in assemblies.SelectMany(a => Types(a.GlobalNamespace)).OrderBy(t => t.ToDisplayString(), StringComparer.Ordinal))
        {
            var inclusion = filter.InclusionOf(type);

            if (type.TypeKind == TypeKind.Interface && Renames(type))
            {
                warnings.Add(Diagnostic(
                    type.ToDisplayString(),
                    "[ClientRename] has no effect on an interface: no generated client names one. The events of a hub's receiver interface are "
                    + "members of the hub's client; rename the hub, or a method of the interface."));
            }

            if (inclusion == false || excluded.Contains(type.OriginalDefinition))
                continue;

            foreach (var member in type.GetMembers().OrderBy(m => m.Name, StringComparer.Ordinal))
            {
                if (member.IsImplicitlyDeclared || filter.WasRead(member))
                    continue;

                switch (member)
                {
                    case IMethodSymbol { MethodKind: MethodKind.Ordinary } method when Renames(method):
                        warnings.Add(Diagnostic(
                            $"{type.ToDisplayString()}.{method.Name}",
                            "[ClientRename] has no effect on this method: it is no controller action, no method a client can invoke on a hub and no "
                            + "method of a hub's receiver interface, so no client has a method for it."));
                        break;

                    // Of a type nothing looked at, a property is unused like the type. Of one that
                    // is part of the client, it is a property that is no member of an emitted type.
                    case IPropertySymbol property when inclusion == true && AttributeReader.Read(property) is not null:
                        warnings.Add(Diagnostic(
                            $"{type.ToDisplayString()}.{property.Name}",
                            "A SignWeave attribute has no effect on this property: it is no member of a generated type. That is a property of a "
                            + "controller or a hub, and a property that is not on the wire (static, not public, ignored)."));
                        break;
                }
            }
        }

        // A property of a base that is flattened into several records is looked at once for each.
        var seen = new HashSet<SignWeaveDiagnostic>();
        warnings.RemoveAll(w =>
            (w.Descriptor == DiagnosticCatalog.AttributeWithoutEffect || w.Descriptor == DiagnosticCatalog.PropertyRenameNotApplied) && !seen.Add(w));
    }

    private static bool Renames(ISymbol symbol) => AttributeReader.Read(symbol) is { Renames.Count: > 0 };

    private static SignWeaveDiagnostic Diagnostic(string subject, string message)
        => new(DiagnosticCatalog.AttributeWithoutEffect, subject, message);

    private static IEnumerable<INamedTypeSymbol> Types(INamespaceSymbol @namespace)
    {
        foreach (var type in @namespace.GetTypeMembers().SelectMany(WithNested))
            yield return type;
        foreach (var type in @namespace.GetNamespaceMembers().SelectMany(Types))
            yield return type;
    }

    private static IEnumerable<INamedTypeSymbol> WithNested(INamedTypeSymbol type)
        => type.GetTypeMembers().SelectMany(WithNested).Prepend(type);
}
