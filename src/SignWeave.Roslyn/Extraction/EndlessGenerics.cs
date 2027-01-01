using Microsoft.CodeAnalysis;

namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// Ends a walk through constructed types that never meets the same one again (#467):
/// <c>class Grow&lt;T&gt; { Grow&lt;List&lt;T&gt;&gt;? Next { get; set; } }</c> holds a <c>Grow&lt;List&lt;int&gt;&gt;</c>, which
/// holds a <c>Grow&lt;List&lt;List&lt;int&gt;&gt;&gt;</c>, and so on. A walk that stops only at a type it is
/// inside of already has no end there.
/// </summary>
/// <remarks>
/// <para>
/// Whether a class is like that is written in its definition, not in the types a walk comes
/// through: <c>Change&lt;Order&gt;</c> with a member <c>Change&lt;Id&lt;Order&gt;&gt;</c> in <c>Order</c> looks
/// like growth, and ends. So the definition is asked, as the runtime asks it of base classes
/// (ECMA-335, II.9.2): each type argument written in a definition is a step from the type
/// parameters in it to the type parameter it is for, and the step grows where the argument is more
/// than the type parameter itself. The types are endless only if steps lead from a type parameter
/// back to itself, and one of them grows.
/// </para>
/// <para>
/// Every walk ends with that. One without an end comes to ever larger types, as there are finitely
/// many of each size, and what makes them larger is such a circle. So it comes to a definition on
/// one again and again, and once with a larger type than before.
/// </para>
/// <para>
/// A walk that has an end is cut as well where the larger construction is written in a member the
/// walk does not come to, one with <c>[BindNever]</c> or a list of them, say. Model binding and its
/// validation fail on such a class themselves.
/// </para>
/// </remarks>
internal static class EndlessGenerics
{
    /// <summary>
    /// Whether the walk stops at <paramref name="next"/>: the type is larger than one of the same
    /// definition the walk is inside of, and the definition holds ever larger ones.
    /// </summary>
    /// <param name="next">The type the walk comes to.</param>
    /// <param name="around">The types it is inside of.</param>
    /// <param name="throughMembers">Whether the walk goes through the public properties of a type, and not only through what it derives from.</param>
    public static bool Grows(INamedTypeSymbol next, IEnumerable<INamedTypeSymbol> around, bool throughMembers)
        => next.IsGenericType
           && around.Any(t => SymbolEqualityComparer.Default.Equals(t.OriginalDefinition, next.OriginalDefinition) && Size(t) < Size(next))
           && HoldsLargerOnes(next.OriginalDefinition, throughMembers);

    /// <summary>The element of an array, or the type arguments of a type and of the types it is declared in (<c>Paging&lt;T&gt;.Items</c>).</summary>
    private static IEnumerable<ITypeSymbol> Arguments(ITypeSymbol type)
        => type is IArrayTypeSymbol array ? [array.ElementType] : WithContaining(type as INamedTypeSymbol).SelectMany(t => t.TypeArguments);

    /// <summary>Whether <paramref name="definition"/> holds a larger construction of itself, directly or through other definitions.</summary>
    internal static bool HoldsLargerOnes(INamedTypeSymbol definition, bool throughMembers)
    {
        foreach (var start in Parameters(definition))
        {
            var reached = new HashSet<(INamedTypeSymbol Definition, ITypeParameterSymbol Parameter, bool Grown)>();
            var open = new Stack<(INamedTypeSymbol Definition, ITypeParameterSymbol Parameter, bool Grown)>();
            open.Push((definition, start, false));
            while (open.TryPop(out var from))
            {
                foreach (var (to, parameter, grows) in Steps(from.Definition, from.Parameter, throughMembers))
                {
                    var next = (to, parameter, from.Grown || grows);
                    if (next == (definition, start, true))
                        return true;
                    if (reached.Add(next))
                        open.Push(next);
                }
            }
        }
        return false;
    }

    /// <summary>The type parameters that <paramref name="parameter"/> is a part of an argument for, in the types written in <paramref name="definition"/>.</summary>
    private static IEnumerable<(INamedTypeSymbol Definition, ITypeParameterSymbol Parameter, bool Grows)> Steps(
        INamedTypeSymbol definition, ITypeParameterSymbol parameter, bool throughMembers)
    {
        IEnumerable<ITypeSymbol?> written = [definition.BaseType, .. definition.Interfaces];
        if (throughMembers)
            written = written.Concat(definition.GetMembers().OfType<IPropertySymbol>()
                .Where(p => p is { DeclaredAccessibility: Accessibility.Public, IsStatic: false, IsIndexer: false, GetMethod: not null }).Select(p => p.Type));

        return from type in written.OfType<ITypeSymbol>().SelectMany(WithParts).OfType<INamedTypeSymbol>()
               from pair in Parameters(type.OriginalDefinition).Zip(Arguments(type))
               where WithParts(pair.Second).Contains(parameter, SymbolEqualityComparer.Default)
               select (type.OriginalDefinition, pair.First, !SymbolEqualityComparer.Default.Equals(pair.Second, parameter));
    }

    private static IEnumerable<ITypeParameterSymbol> Parameters(INamedTypeSymbol definition)
        => WithContaining(definition).SelectMany(t => t.TypeParameters);

    private static IEnumerable<INamedTypeSymbol> WithContaining(INamedTypeSymbol? type)
    {
        for (; type is not null; type = type.ContainingType)
            yield return type;
    }

    /// <summary>The type, its arguments, the arguments of those, and so on.</summary>
    public static IEnumerable<ITypeSymbol> WithParts(ITypeSymbol type) => Arguments(type).SelectMany(WithParts).Prepend(type);

    private static int Size(ITypeSymbol type) => WithParts(type).Count();
}
