using Microsoft.CodeAnalysis;
using SignWeave.Core.IR;

namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// Mutable map of <see cref="INamedTypeSymbol"/> to a stable <see cref="TypeId"/>,
/// plus a registry of completed <see cref="TypeDefinition"/>s.
/// </summary>
internal sealed class TypeRegistry
{
    private readonly Dictionary<string, TypeId> _idsByDisplayName = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TypeDefinition> _definitionsById = new(StringComparer.Ordinal);
    private readonly Dictionary<string, INamedTypeSymbol> _symbolsById = new(StringComparer.Ordinal);

    private static readonly SymbolDisplayFormat FullyQualifiedFormat = new(
        globalNamespaceStyle: SymbolDisplayGlobalNamespaceStyle.Omitted,
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypesAndNamespaces,
        genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
        miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes);

    public TypeId GetOrCreateId(INamedTypeSymbol symbol)
    {
        var openSymbol = symbol.OriginalDefinition;
        var display = openSymbol.ToDisplayString(FullyQualifiedFormat);

        if (_idsByDisplayName.TryGetValue(display, out var existing))
            return existing;

        var id = new TypeId(display);
        _idsByDisplayName[display] = id;
        _symbolsById[id.Value] = openSymbol;
        return id;
    }

    /// <summary>The (open) symbol an id was created for, so a missing definition can be explained.</summary>
    public INamedTypeSymbol? SymbolFor(TypeId id) => _symbolsById.GetValueOrDefault(id.Value);

    public bool IsDefined(TypeId id) => _definitionsById.ContainsKey(id.Value);

    /// <summary>The definition registered for an id, or null when the model has none for it.</summary>
    public TypeDefinition? DefinitionFor(TypeId id) => _definitionsById.GetValueOrDefault(id.Value);

    public void Register(TypeDefinition definition)
    {
        _definitionsById[definition.Id.Value] = definition;
    }

    /// <summary>
    /// Returns all registered definitions, sorted by id for deterministic output.
    /// </summary>
    public IReadOnlyList<TypeDefinition> SnapshotOrdered()
        => _definitionsById.Values
            .OrderBy(d => d.Id.Value, StringComparer.Ordinal)
            .ToList();
}
