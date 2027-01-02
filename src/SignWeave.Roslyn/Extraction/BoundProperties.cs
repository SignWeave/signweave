using Microsoft.CodeAnalysis;

namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// The properties model binding sees of an object it binds member by member, a query object or a
/// form: of several with one name (an <c>override</c>, a <c>new</c>) the one of the most derived
/// class, once (<c>OverriddenMemberBindingTests</c>). Its attributes are its own and those of the
/// properties it overrides (<see cref="InheritedAttributes"/>); a hidden property has no say.
/// </summary>
internal static class BoundProperties
{
    /// <summary>The public properties with a getter, those of the base-most class first.</summary>
    public static IEnumerable<IPropertySymbol> Of(INamedTypeSymbol type)
    {
        var chain = new List<INamedTypeSymbol>();
        for (var current = type; current is { SpecialType: not SpecialType.System_Object and not SpecialType.System_ValueType }; current = current.BaseType)
            chain.Insert(0, current);

        var declared = chain.SelectMany(t => t.GetMembers().OfType<IPropertySymbol>()).Where(p => !p.IsIndexer).ToList();
        var visible = new Dictionary<string, IPropertySymbol>(StringComparer.Ordinal);
        foreach (var property in declared)
            visible[property.Name] = property;

        return declared.Select(p => p.Name).Distinct(StringComparer.Ordinal).Select(name => visible[name])
            .Where(p => p is { IsStatic: false, DeclaredAccessibility: Accessibility.Public, GetMethod: not null });
    }
}
