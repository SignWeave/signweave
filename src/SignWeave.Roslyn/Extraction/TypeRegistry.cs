using Microsoft.CodeAnalysis;
using SignWeave.Core.IR;

namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// Mutable map of <see cref="INamedTypeSymbol"/> to a stable <see cref="TypeId"/>.
/// In Task 3 only the id-issuance side is exposed; Task 8 will add registration
/// and ordered snapshotting.
/// </summary>
internal sealed class TypeRegistry
{
    private readonly Dictionary<string, TypeId> _idsByDisplayName = new(StringComparer.Ordinal);

    /// <summary>
    /// Returns a deterministic <see cref="TypeId"/> for the open-generic form of
    /// <paramref name="symbol"/>. Calling repeatedly with the same symbol (or any
    /// constructed instance of it) returns the same id.
    /// </summary>
    public TypeId GetOrCreateId(INamedTypeSymbol symbol)
    {
        var openSymbol = symbol.OriginalDefinition;
        var display = openSymbol.ToDisplayString(FullyQualifiedFormat);

        if (_idsByDisplayName.TryGetValue(display, out var existing))
            return existing;

        var id = new TypeId(display);
        _idsByDisplayName[display] = id;
        return id;
    }

    private static readonly SymbolDisplayFormat FullyQualifiedFormat = new(
        globalNamespaceStyle: SymbolDisplayGlobalNamespaceStyle.Omitted,
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypesAndNamespaces,
        genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
        miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes);
}
