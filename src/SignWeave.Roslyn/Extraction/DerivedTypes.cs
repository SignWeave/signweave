using Microsoft.CodeAnalysis;

namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// Which types may arrive as an instance of another type (#269, ADR 0038, addendum). The server
/// writes the run-time type of a body (<c>RuntimeTypePremiseTests</c>), so a member a type lacks
/// tells it apart only where no instance of another type can stand for it. Computed once per
/// run: every type of the source the generator reads (the backend's assembly and the referenced
/// projects whose source is at hand) is walked once, and each of its base types, direct or
/// indirect, is noted as having a derived type.
/// </summary>
internal sealed class DerivedTypes
{
    private readonly IReadOnlySet<IAssemblySymbol> _source;
    private readonly Dictionary<INamedTypeSymbol, INamedTypeSymbol> _derived;

    private DerivedTypes(IReadOnlySet<IAssemblySymbol> source, Dictionary<INamedTypeSymbol, INamedTypeSymbol> derived)
        => (_source, _derived) = (source, derived);

    /// <param name="compilation">The backend.</param>
    /// <param name="owned">
    /// The assemblies whose source the generator reads, as the type graph walks them; null for the
    /// backend's assembly alone.
    /// </param>
    public static DerivedTypes Of(Compilation compilation, IReadOnlySet<IAssemblySymbol>? owned)
    {
        var source = owned is { Count: > 0 } ? owned : new HashSet<IAssemblySymbol>(SymbolEqualityComparer.Default) { compilation.Assembly };
        var derived = new Dictionary<INamedTypeSymbol, INamedTypeSymbol>(SymbolEqualityComparer.Default);
        foreach (var assembly in source)
        {
            foreach (var type in TypesOf(assembly.GlobalNamespace))
            {
                for (var baseType = type.BaseType; baseType is { SpecialType: not SpecialType.System_Object }; baseType = baseType.BaseType)
                {
                    // The first derived type by its full name, so the warning that names one is the same on every run.
                    var key = baseType.OriginalDefinition;
                    if (!derived.TryGetValue(key, out var known) || string.CompareOrdinal(Name(type, full: true), Name(known, full: true)) < 0)
                        derived[key] = type;
                }
            }
        }
        return new DerivedTypes(source, derived);
    }

    /// <summary>
    /// Why an instance of another type may arrive for <paramref name="type"/>, which may then carry
    /// any member; null where none can: a sealed type, a struct, and a class or record of the source
    /// the generator reads that no type of that source derives from. A derived type in an assembly
    /// whose source is not read is not seen (ADR 0038, addendum: <c>sealed</c> rules it out).
    /// </summary>
    public string? WhyOpen(INamedTypeSymbol type)
    {
        type = type.OriginalDefinition;
        var name = Name(type, full: false);
        const string AnyMember = "what arrives is an instance of another type, which may carry any member";
        if (type.SpecialType == SpecialType.System_Object)
            return $"{name} may be anything";
        if (type.TypeKind == TypeKind.Interface)
            return $"{name} is an interface: {AnyMember}";
        if (type.IsValueType || type.IsSealed)
            return null;
        if (type.IsAbstract)
            return $"{name} is abstract: {AnyMember}";
        if (type.ContainingAssembly is null || !_source.Contains(type.ContainingAssembly))
            return $"{name} is declared in a compiled assembly, whose derived types are not known, so it may carry any member";
        return _derived.TryGetValue(type, out var derived)
            ? $"{name} has the derived type {Name(derived, full: false)}, which may carry any member"
            : null;
    }

    private static IEnumerable<INamedTypeSymbol> TypesOf(INamespaceSymbol ns)
    {
        foreach (var type in ns.GetTypeMembers())
        {
            foreach (var nested in WithNested(type))
                yield return nested;
        }
        foreach (var inner in ns.GetNamespaceMembers())
        {
            foreach (var type in TypesOf(inner))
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

    private static string Name(INamedTypeSymbol type, bool full)
        => type.ToDisplayString(full ? SymbolDisplayFormat.FullyQualifiedFormat : SymbolDisplayFormat.MinimallyQualifiedFormat);
}
