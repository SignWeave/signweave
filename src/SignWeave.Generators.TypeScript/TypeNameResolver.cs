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

    /// <summary>
    /// The globals the code of <c>rest-client.ts</c> and <c>hub-client.ts</c> itself uses, as a
    /// type or a value (#243). A schema type of such a name would hide the global there, so those
    /// files import it under an alias: the name behind a <c>$</c>, which no C# name has. The
    /// types of the arms (#292) are imported into <c>rest-client.ts</c> from the runtime, so a
    /// schema type of such a name, which a backend may well have (<c>ApiResponse</c>), is aliased too.
    /// </summary>
    public static readonly IReadOnlySet<string> ClientGlobals = new HashSet<string>(StringComparer.Ordinal)
    {
        "Promise", "String", "JSON", "Error", "Map", "ReadonlyMap", "FormData", "Blob", "Object", "Record",
        "ApiResponse", "ApiResponseOptionalBody", "ApiResponseNoBody", "ApiResponseWithKind", "ApiResponseWithoutKind",
        "ApiResponseNullWithoutKind", "UnexpectedResponse", "SuccessStatus",
    };

    /// <summary>What an alias starts with.</summary>
    public const char AliasMark = '$';

    private readonly Dictionary<TypeId, string> _names = [];
    private readonly IReadOnlySet<string>? _aliased;

    public TypeNameResolver(IEnumerable<TypeDefinition> types)
    {
        var all = types.ToList();
        foreach (var type in all)
            _names[type.Id] = type.Name;
        Shapes = new TypeShapes(all);
    }

    private TypeNameResolver(TypeNameResolver resolver, IReadOnlySet<string> aliased)
    {
        _names = resolver._names;
        Shapes = resolver.Shapes;
        _aliased = aliased;
    }

    /// <summary>The resolver of a file that imports the schema's types and uses <see cref="ClientGlobals"/>: their names are aliases there.</summary>
    public TypeNameResolver ImportingInto() => new(this, ClientGlobals);

    /// <summary>
    /// The resolver of a file that uses <see cref="ClientGlobals"/> and declares or imports
    /// <paramref name="names"/> as well (<c>queries.ts</c>, ADR 0041): a schema type of any of
    /// those names is an alias there.
    /// </summary>
    public TypeNameResolver ImportingInto(IEnumerable<string> names)
        => new(this, new HashSet<string>(ClientGlobals.Concat(names), StringComparer.Ordinal));

    /// <summary>The import of a name this resolver gave: <c>Promise as $Promise</c> for an alias, else the name.</summary>
    public static string ImportOf(string name) => name[0] == AliasMark ? $"{name[1..]} as {name}" : name;

    private string Aliased(string name) => _aliased?.Contains(name) == true ? AliasMark + name : name;

    /// <summary>The request and response shapes of the model's types.</summary>
    public TypeShapes Shapes { get; }

    public static TypeNameResolver For(Model model) => new(model.Types);

    /// <summary>The type's name, which is also the identifier of its response shape.</summary>
    public string Resolve(TypeId id)
        => Aliased(Name(id));

    private string Name(TypeId id)
        => _names.TryGetValue(id, out var name) ? name : Naming.TypeIdToTsName(id);

    /// <summary>
    /// The identifier a position of <paramref name="direction"/> names the type by: the name
    /// with <see cref="RequestSuffix"/> where the type is sent and has two shapes, else the name.
    /// </summary>
    public string Resolve(TypeId id, TypeDirections direction)
        => Aliased(direction == TypeDirections.Sent && Shapes.HasTwoShapes(id) ? Name(id) + RequestSuffix : Name(id));
}
