using Microsoft.CodeAnalysis;

namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// Ends a walk through constructed types that never meets the same one again (#467):
/// <c>class Grow&lt;T&gt; { Grow&lt;List&lt;T&gt;&gt;? Next { get; set; } }</c> holds a <c>Grow&lt;List&lt;int&gt;&gt;</c>, which
/// holds a <c>Grow&lt;List&lt;List&lt;int&gt;&gt;&gt;</c>, and so on. A walk that stops only at a type it is
/// inside of already has no end there.
/// </summary>
internal static class EndlessGenerics
{
    /// <summary>
    /// Whether <paramref name="next"/> is a generic type the walk is inside of already, with
    /// something added: <c>Grow&lt;List&lt;int&gt;&gt;</c> inside <c>Grow&lt;int&gt;</c>.
    /// </summary>
    /// <remarks>
    /// Every walk without an end comes to such a type (Kruskal's tree theorem: of infinitely many
    /// terms over finitely many names, one is contained in a later one). One with an end does not:
    /// <c>Page&lt;Page&lt;Item&gt;&gt;</c> holds the smaller <c>Page&lt;Item&gt;</c>, and a <c>List&lt;Order&gt;</c> may
    /// hold a <c>List&lt;Line&gt;</c> at any depth.
    /// </remarks>
    /// <param name="next">The type the walk comes to.</param>
    /// <param name="around">The types it is inside of.</param>
    public static bool Grows(INamedTypeSymbol next, IEnumerable<INamedTypeSymbol> around)
        => next.IsGenericType
           && around.Any(t => SymbolEqualityComparer.Default.Equals(t.OriginalDefinition, next.OriginalDefinition) && IsContainedIn(t, next));

    /// <summary>Whether <paramref name="small"/> is <paramref name="large"/> with zero or more types around its parts taken away.</summary>
    private static bool IsContainedIn(ITypeSymbol small, ITypeSymbol large)
    {
        if (SymbolEqualityComparer.Default.Equals(small, large))
            return true;

        var parts = Arguments(large);
        if (parts.Any(part => IsContainedIn(small, part)))
            return true;

        return (small, large) switch
        {
            (IArrayTypeSymbol a, IArrayTypeSymbol b) => a.Rank == b.Rank && IsContainedIn(a.ElementType, b.ElementType),
            (INamedTypeSymbol, INamedTypeSymbol) => parts.Count > 0
                && SymbolEqualityComparer.Default.Equals(small.OriginalDefinition, large.OriginalDefinition)
                && Arguments(small).Zip(parts).All(pair => IsContainedIn(pair.First, pair.Second)),
            _ => false,
        };
    }

    /// <summary>The element of an array, or the type arguments of a type and of the types it is declared in (<c>Paging&lt;T&gt;.Items</c>).</summary>
    private static List<ITypeSymbol> Arguments(ITypeSymbol type)
    {
        if (type is IArrayTypeSymbol array)
            return [array.ElementType];

        var arguments = new List<ITypeSymbol>();
        for (var current = type as INamedTypeSymbol; current is not null; current = current.ContainingType)
            arguments.AddRange(current.TypeArguments);
        return arguments;
    }
}
