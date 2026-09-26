using SignWeave.Core.IR;

namespace SignWeave.Generators.DotNet;

/// <summary>
/// Per-model resolver from a <see cref="TypeId"/> to the identifier the type is emitted under.
/// A defined type uses its <see cref="TypeDefinition.Name"/>, which already carries a type-level
/// <c>[ClientRename]</c> resolved for the extraction target. An id without a definition (an
/// external type) falls back to the simple name derived from the id. Every place that emits a
/// type's identifier — declarations, references, <c>[JsonDerivedType]</c> variants and base
/// types — must go through this resolver, or a rename silently fails to apply there.
/// </summary>
internal sealed class TypeNameResolver
{
    private readonly Dictionary<TypeId, string> _names = [];

    public TypeNameResolver(IEnumerable<TypeDefinition> types)
    {
        foreach (var type in types)
            _names[type.Id] = type.Name;
    }

    public static TypeNameResolver For(Model model) => new(model.Types);

    public string Resolve(TypeId id)
        => _names.TryGetValue(id, out var name) ? name : Naming.TypeIdToCsName(id);
}
