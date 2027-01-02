using Microsoft.CodeAnalysis;

namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// The attributes of an action and of its parameters as MVC reads them (#47): with those of
/// the methods it overrides, and of their parameters at the same position. So it reads those of
/// a property of a query object or a form. The framework asks reflection with
/// <c>inherit: true</c>; this is the same rule read from the symbols.
/// </summary>
internal static class InheritedAttributes
{
    private const string AttributeUsage = "System.AttributeUsageAttribute";

    /// <summary>
    /// The symbol's attributes. For a method or a property that overrides another, or a parameter
    /// of such a method, also the attributes of what it overrides that are inherited: those whose
    /// <c>[AttributeUsage]</c> does not say <c>Inherited = false</c>, and of an attribute that
    /// is not <c>AllowMultiple</c> only the one nearest to the symbol. Any other symbol has
    /// its own attributes: a class's base classes are walked where they are read.
    /// </summary>
    public static IReadOnlyList<AttributeData> Of(ISymbol symbol)
    {
        var chain = symbol switch
        {
            IMethodSymbol method => Overridden(method).Cast<ISymbol>().ToList(),
            IPropertySymbol property => Overridden(property).Cast<ISymbol>().ToList(),
            IParameterSymbol { ContainingSymbol: IMethodSymbol method } parameter => Overridden(method)
                .Where(m => m.Parameters.Length > parameter.Ordinal)
                .Select(m => (ISymbol)m.Parameters[parameter.Ordinal])
                .ToList(),
            _ => [],
        };
        if (chain.Count < 2)
            return symbol.GetAttributes();

        var attributes = new List<AttributeData>(chain[0].GetAttributes());
        foreach (var below in chain.Skip(1))
        {
            // Decided against what is there before this level: several of one kind on one
            // declaration are all inherited or none.
            var present = attributes.Select(a => a.AttributeClass).ToHashSet<INamedTypeSymbol?>(SymbolEqualityComparer.Default);
            foreach (var attribute in below.GetAttributes())
            {
                if (attribute.AttributeClass is not { } type)
                    continue;

                var (inherited, allowMultiple) = Usage(type);
                if (inherited && (allowMultiple || !present.Contains(type)))
                    attributes.Add(attribute);
            }
        }
        return attributes;
    }

    /// <summary>The method and those it overrides, nearest first.</summary>
    private static IEnumerable<IMethodSymbol> Overridden(IMethodSymbol method)
    {
        for (var current = method; current is not null; current = current.OverriddenMethod)
            yield return current;
    }

    private static IEnumerable<IPropertySymbol> Overridden(IPropertySymbol property)
    {
        for (var current = property; current is not null; current = current.OverriddenProperty)
            yield return current;
    }

    /// <summary>What the attribute's <c>[AttributeUsage]</c>, or that of its nearest base, says; inherited and single by default.</summary>
    private static (bool Inherited, bool AllowMultiple) Usage(INamedTypeSymbol attribute)
    {
        for (var type = attribute; type is not null; type = type.BaseType)
        {
            var usage = type.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == AttributeUsage);
            if (usage is null)
                continue;

            bool Named(string name, bool fallback)
                => usage.NamedArguments.FirstOrDefault(n => n.Key == name).Value.Value is bool value ? value : fallback;
            return (Named("Inherited", true), Named("AllowMultiple", false));
        }
        return (true, false);
    }
}
