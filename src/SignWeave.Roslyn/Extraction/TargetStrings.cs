using Microsoft.CodeAnalysis;
using SignWeave.Config;
using SignWeave.Core.Diagnostics;
using SignWeave.Roslyn.Analysis;

namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// Reports <c>Targets</c> strings in <c>[ClientInclude/Exclude/Rename]</c> that name neither a
/// configured consumer nor an adapter (SW5003, ADR 0022): they match nothing, so the attribute
/// silently has no effect. Every type and member of the source assemblies is checked, whether this
/// target reaches it or not, so each consumer of a run reports the same warnings.
/// </summary>
internal static class TargetStrings
{
    public static void Check(
        IEnumerable<IAssemblySymbol> assemblies, SignWeaveConfig? config, ICollection<SignWeaveDiagnostic> diagnostics)
    {
        var known = (config?.Targets.Select(t => t.Name!) ?? [])
            .Concat(Adapters.All)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        foreach (var assembly in assemblies.OrderBy(a => a.Name, StringComparer.Ordinal))
        {
            foreach (var type in TypesIn(assembly.GlobalNamespace))
            {
                CheckSymbol(type, known, diagnostics);
                foreach (var member in type.GetMembers())
                {
                    if (member is IMethodSymbol { MethodKind: MethodKind.Ordinary } or IPropertySymbol)
                        CheckSymbol(member, known, diagnostics);
                }
            }
        }
    }

    private static void CheckSymbol(ISymbol symbol, IReadOnlyList<string> known, ICollection<SignWeaveDiagnostic> diagnostics)
    {
        if (AttributeReader.Read(symbol) is not { } attributes)
            return;

        var strings = attributes.IncludeTargets
            .Concat(attributes.ExcludeTargets)
            .Concat(attributes.Renames.SelectMany(r => r.Targets))
            .Distinct(StringComparer.Ordinal);
        foreach (var value in strings)
        {
            if (known.Contains(value, StringComparer.Ordinal))
                continue;

            var suggestion = Spelling.Suggest(value, known);
            diagnostics.Add(new SignWeaveDiagnostic(
                DiagnosticCatalog.UnknownTargetName,
                symbol.ToDisplayString(),
                $"'{value}' in Targets names no configured consumer and no adapter ({string.Join(", ", known)}), so it matches nothing."
                + (suggestion is null ? string.Empty : $" Did you mean '{suggestion}'?")));
        }
    }

    private static IEnumerable<INamedTypeSymbol> TypesIn(INamespaceSymbol ns)
    {
        foreach (var type in ns.GetTypeMembers())
        {
            foreach (var nested in WithNested(type))
                yield return nested;
        }

        foreach (var child in ns.GetNamespaceMembers())
        {
            foreach (var type in TypesIn(child))
                yield return type;
        }
    }

    private static IEnumerable<INamedTypeSymbol> WithNested(INamedTypeSymbol type)
    {
        yield return type;
        foreach (var nested in type.GetTypeMembers())
        {
            foreach (var inner in WithNested(nested))
                yield return inner;
        }
    }
}
