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
    public const string RequestSuffix = TypeShapes.RequestSuffix;

    /// <summary>
    /// The globals the code of <c>rest-client.ts</c> and <c>hub-client.ts</c> itself uses, as a
    /// type or a value (#243). A schema type of such a name would hide the global there, so those
    /// files import it under an alias: the name behind a <c>$</c>, which no C# name has. The
    /// types of the arms (#292) are imported into <c>rest-client.ts</c> from the runtime, so a
    /// schema type of such a name, which a backend may well have (<c>ApiResponse</c>), is aliased too.
    /// </summary>
    public static readonly IReadOnlySet<string> ClientGlobals = new HashSet<string>(StringComparer.Ordinal)
    {
        "Promise", "String", "JSON", "Error", "Map", "ReadonlyMap", "FormData", "Blob", "Object", "Record", "Omit",
        "ApiResponse", "ApiResponseOptionalBody", "ApiResponseNoBody", "ApiResponseWithKind", "ApiResponseWithoutKind",
        "ApiResponseNullWithoutKind", "UnexpectedResponse", "SuccessStatus",
    };

    /// <summary>What an alias starts with.</summary>
    public const char AliasMark = '$';

    private readonly Dictionary<TypeId, string> _names = [];
    private readonly IReadOnlySet<string>? _aliased;
    private readonly NamingConvention _restNaming;

    /// <summary>The enums of the model; every other named type in a field is a record or a union.</summary>
    private readonly HashSet<TypeId> _enums;

    public TypeNameResolver(IEnumerable<TypeDefinition> types, NamingConvention restNaming = default)
    {
        var all = types.ToList();
        foreach (var type in all)
            _names[type.Id] = type.Name;
        Shapes = new TypeShapes(all);
        _restNaming = restNaming;
        _enums = all.OfType<EnumType>().Select(t => t.Id).ToHashSet();
    }

    private TypeNameResolver(TypeNameResolver resolver, IReadOnlySet<string> aliased)
    {
        _names = resolver._names;
        Shapes = resolver.Shapes;
        _restNaming = resolver._restNaming;
        _enums = resolver._enums;
        _aliased = aliased;
    }

    /// <summary>The resolver of a file that imports the schema's types and uses <see cref="ClientGlobals"/>: their names are aliases there.</summary>
    public TypeNameResolver ImportingInto() => new(this, ClientGlobals);

    /// <summary>
    /// The resolver of a file that uses <see cref="ClientGlobals"/> and declares or imports
    /// <paramref name="names"/> as well (<c>queries.ts</c>, ADR 0041; the params objects of
    /// <c>rest-client.ts</c>, ADR 0044): a schema type of any of those names is an alias there.
    /// </summary>
    public TypeNameResolver ImportingInto(IEnumerable<string> names)
        => new(this, new HashSet<string>(ClientGlobals.Concat(names), StringComparer.Ordinal));

    /// <summary>The import of a name this resolver gave: <c>Promise as $Promise</c> for an alias, else the name.</summary>
    public static string ImportOf(string name) => name[0] == AliasMark ? $"{name[1..]} as {name}" : name;

    private string Aliased(string name) => _aliased?.Contains(name) == true ? AliasMark + name : name;

    /// <summary>The request and response shapes of the model's types.</summary>
    public TypeShapes Shapes { get; }

    public static TypeNameResolver For(Model model) => new(model.Types, model.Serialization.Rest.PropertyNaming);

    /// <summary>
    /// The type of a parameter that is sent member by member, in a query or a form (#293, ADR
    /// 0042): <paramref name="rendered"/> without the keys model binding never sets, the fields
    /// and non-public properties only the serializer reads. Such a key is in the type only
    /// because a JSON body of the same record has it. The same holds at every depth: an object
    /// inside the parameter that is sent member by member (<paramref name="members"/>) loses such
    /// keys too. The type is unchanged where nothing is left out.
    /// </summary>
    public string SentMemberByMember(TypeRef type, string rendered, IReadOnlyList<RestQueryMember>? members)
        => WithoutNotBound(type, rendered, members, depth: 0) ?? rendered;

    /// <summary>
    /// <paramref name="expression"/>, a type expression of <paramref name="type"/>, without
    /// what is never sent; null where nothing is left out. An object inside it is replaced
    /// through a mapped type over the keys of <paramref name="expression"/>, which keeps each
    /// key as optional as it is in the schema. The conditional type is applied to each part of
    /// a union on its own, so an object that may be null or undefined stays so.
    /// </summary>
    private string? WithoutNotBound(TypeRef type, string expression, IReadOnlyList<RestQueryMember>? members, int depth)
    {
        if (type is not NamedTypeRef named)
            return null;
        var key = "K" + depth;
        var value = "V" + depth;
        var nested = new List<string>();
        foreach (var member in members ?? [])
        {
            if (Shapes.Field(named.Target, member.Field) is not { } field)
                continue;
            // A type the backend parses itself is sent as its text (#315), also as the element of
            // a collection and the key or value of a dictionary. Where a JSON payload of the same
            // record has it as an object, the parameter's type has the text in its place; null and
            // undefined stay what they are.
            if (member.Members is null && !field.IsSentAsText
                && TypeShapes.TextOf(field.Type, id => !_enums.Contains(id)) is var text && text != field.Type && text == member.Type)
            {
                var rendered = TypeRenderer.Render(text, this, direction: TypeDirections.Sent);
                nested.Add($"{key} extends {TsSyntax.Quoted(Naming.FieldName(field, _restNaming))} ? ({expression}[{key}] extends infer {value} ? {value} extends object ? {rendered} : {value} : never) : ");
                continue;
            }
            if (member.Members is null)
                continue;
            if (WithoutNotBound(member.Type, value, member.Members, depth + 1) is { } inner)
                nested.Add($"{key} extends {TsSyntax.Quoted(Naming.FieldName(field, _restNaming))} ? ({expression}[{key}] extends infer {value} ? {value} extends object ? {inner} : {value} : never) : ");
        }

        var keys = Shapes.NotBound(named.Target).Select(f => TsSyntax.Quoted(Naming.FieldName(f, _restNaming))).Distinct().ToList();
        if (nested.Count == 0 && keys.Count == 0)
            return null;
        var shape = nested.Count == 0 ? expression : $"{{ [{key} in keyof {expression}]: {string.Concat(nested)}{expression}[{key}] }}";
        // The global Omit; a schema type of that name is an alias in the files that use this.
        return keys.Count == 0 ? shape : $"Omit<{shape}, {string.Join(" | ", keys)}>";
    }

    /// <summary>The type's name, which is also the identifier of its response shape.</summary>
    public string Resolve(TypeId id)
        => Aliased(Name(id));

    private string Name(TypeId id)
        => _names.TryGetValue(id, out var name) ? name : Naming.TypeIdToTsName(id);

    /// <summary>
    /// The identifier a position of <paramref name="direction"/> names the type by: the name of
    /// its request shape where the type is sent and has two shapes (<see cref="TypeShapes.RequestName"/>),
    /// else the name.
    /// </summary>
    public string Resolve(TypeId id, TypeDirections direction)
        => Aliased(direction == TypeDirections.Sent && Shapes.HasTwoShapes(id) ? Shapes.RequestName(id) : Name(id));
}
