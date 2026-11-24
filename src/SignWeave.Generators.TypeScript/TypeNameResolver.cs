using SignWeave.Core.IR;

namespace SignWeave.Generators.TypeScript;

/// <summary>
/// Per-model resolver from a <see cref="TypeId"/> to the identifier the type is emitted under.
/// A defined type uses its <see cref="TypeDefinition.Name"/>, which already carries a type-level
/// <c>[ClientRename]</c> resolved for the extraction target. An id without a definition (an
/// external type) falls back to the simple name derived from the id. Every place that emits a
/// type's identifier — definitions, references, union variants and <c>import type</c> lists —
/// must go through this resolver, or a rename silently fails to apply there.
/// <para>
/// A type with two shapes (ADR 0033) has two identifiers: its name for the response shape, and
/// its name with <see cref="RequestSuffix"/> for the request shape. A position that names a type
/// says which it means, with the direction the type has there.
/// </para>
/// </summary>
internal sealed class TypeNameResolver
{
    /// <summary>What the request shape of a type with two shapes has behind its name.</summary>
    public const string RequestSuffix = "Input";

    private readonly Dictionary<TypeId, string> _names = [];

    public TypeNameResolver(IEnumerable<TypeDefinition> types)
    {
        var all = types.ToList();
        foreach (var type in all)
            _names[type.Id] = type.Name;
        Shapes = new TypeShapes(all);
    }

    /// <summary>The request and response shapes of the model's types.</summary>
    public TypeShapes Shapes { get; }

    public static TypeNameResolver For(Model model) => new(model.Types);

    /// <summary>The type's name, which is also the identifier of its response shape.</summary>
    public string Resolve(TypeId id)
        => _names.TryGetValue(id, out var name) ? name : Naming.TypeIdToTsName(id);

    /// <summary>
    /// The identifier a position of <paramref name="direction"/> names the type by: the name
    /// with <see cref="RequestSuffix"/> where the type is sent and has two shapes, else the name.
    /// </summary>
    public string Resolve(TypeId id, TypeDirections direction)
        => direction == TypeDirections.Sent && Shapes.HasTwoShapes(id) ? Resolve(id) + RequestSuffix : Resolve(id);
}
