using Microsoft.CodeAnalysis;
using SignWeave.Core.Diagnostics;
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
    private readonly Dictionary<string, List<SignWeaveDiagnostic>> _diagnosticsById = new(StringComparer.Ordinal);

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

    /// <summary>Remembers what was reported while the type of <paramref name="id"/> was built.</summary>
    public void NoteDiagnostics(TypeId id, IReadOnlyCollection<SignWeaveDiagnostic> diagnostics)
    {
        if (diagnostics.Count == 0)
            return;

        if (!_diagnosticsById.TryGetValue(id.Value, out var noted))
            _diagnosticsById[id.Value] = noted = [];
        noted.AddRange(diagnostics);
    }

    /// <summary>
    /// Takes a definition out again, because nothing emitted references it (#176). Returns the
    /// diagnostics noted for it, which are about a type the model no longer has.
    /// </summary>
    public IReadOnlyList<SignWeaveDiagnostic> Remove(TypeId id)
    {
        _definitionsById.Remove(id.Value);
        return _diagnosticsById.Remove(id.Value, out var noted) ? noted : [];
    }

    /// <summary>
    /// Returns all registered definitions, sorted by id for deterministic output.
    /// </summary>
    public IReadOnlyList<TypeDefinition> SnapshotOrdered()
        => _definitionsById.Values
            .OrderBy(d => d.Id.Value, StringComparer.Ordinal)
            .ToList();
}
