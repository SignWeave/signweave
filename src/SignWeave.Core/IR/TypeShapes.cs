namespace SignWeave.Core.IR;

/// <summary>
/// The two shapes of a model's types (ADR 0033), derived from the facts the IR holds: the
/// <b>request shape</b> is what a client sends (<see cref="TypeDirections.Sent"/>), the
/// <b>response shape</b> what it receives (<see cref="TypeDirections.Received"/>).
/// <list type="bullet">
///   <item>A field is in the request shape when the server reads it, and optional there when a
///   payload does not need its key. The request shape never demands a key the response shape
///   of the same type may lack, unless the backend requires it explicitly: the server reads a
///   member it leaves out as the very null or default it left out.</item>
///   <item>A field is in the response shape when the server writes it, and optional there only
///   when the server may leave its key out.</item>
///   <item>A type <see cref="HasTwoShapes">has two shapes</see> when it is used in both
///   directions and the two differ: in a field, or in a type a field refers to.</item>
/// </list>
/// An adapter decides what it makes of the two shapes; nothing here names an emitted type.
/// </summary>
public sealed class TypeShapes
{
    private const string UnionIdSuffix = ":union";

    private readonly Dictionary<string, TypeDefinition> _byId;
    private readonly HashSet<string> _twoShapes = new(StringComparer.Ordinal);
    private readonly HashSet<string> _bases = new(StringComparer.Ordinal);

    public TypeShapes(IReadOnlyList<TypeDefinition> types)
    {
        _byId = new Dictionary<string, TypeDefinition>(StringComparer.Ordinal);
        foreach (var type in types)
            _byId[type.Id.Value] = type;
        foreach (var record in types.OfType<RecordType>())
        {
            if (record.BaseType is { } baseId)
                _bases.Add(baseId.Value);
        }

        // A type differs through its own fields, or through a type it refers to that has two
        // shapes; the second can run in circles, so it is repeated until nothing changes.
        var changed = true;
        while (changed)
        {
            changed = false;
            foreach (var type in types)
            {
                if (!_twoShapes.Contains(type.Id.Value) && !IsOnlyABase(type) && IsUsedIn(type, TypeDirections.Sent) && IsUsedIn(type, TypeDirections.Received) && Differs(type))
                {
                    _twoShapes.Add(type.Id.Value);
                    changed = true;
                }
            }
        }
    }

    public static TypeShapes For(Model model) => new(model.Types);

    /// <summary>
    /// The ids of the records that are only ever bound member by member, from a query or a form
    /// (a query object and the objects in it), and never part of a JSON payload a client sends.
    /// A client leaves a missing member of such a record out of the request whether the key is
    /// absent or <c>undefined</c> (#262).
    /// </summary>
    public static IReadOnlySet<string> BoundOnly(Model model)
    {
        var bound = new HashSet<string>(BoundMemberByMember(model), StringComparer.Ordinal);
        if (bound.Count == 0)
            return bound;

        var byId = model.Types.ToDictionary(t => t.Id.Value, StringComparer.Ordinal);
        var json = new HashSet<string>(StringComparer.Ordinal);
        void Visit(TypeRef type)
        {
            switch (type)
            {
                case NamedTypeRef named:
                    foreach (var argument in named.TypeArguments)
                        Visit(argument);
                    if (!json.Add(named.Target.Value) || !byId.TryGetValue(named.Target.Value, out var definition))
                        return;
                    switch (definition)
                    {
                        case RecordType record:
                            foreach (var field in record.Fields)
                                Visit(field.Type);
                            if (record.BaseType is { } baseId)
                                Visit(new NamedTypeRef { Target = baseId });
                            if (record.AdditionalProperties is { } extra)
                                Visit(extra.ValueType);
                            break;
                        case UnionType union:
                            foreach (var variant in union.Variants)
                                Visit(new NamedTypeRef { Target = variant.Target });
                            break;
                        case AliasType alias:
                            Visit(alias.Target);
                            break;
                    }
                    break;
                case ArrayTypeRef array:
                    Visit(array.Element);
                    break;
                case ListTypeRef list:
                    Visit(list.Element);
                    break;
                case MapTypeRef map:
                    Visit(map.Key);
                    Visit(map.Value);
                    break;
            }
        }

        foreach (var operation in model.Rest.SelectMany(r => r.Operations))
        {
            if (operation.Body is { } body)
                Visit(body.Type);
        }
        foreach (var hub in model.Hubs)
        {
            foreach (var parameter in hub.ServerMethods.SelectMany(m => m.Parameters))
                Visit(parameter.Type);
            foreach (var method in hub.ReceiverMethods)
            {
                if (method.ReturnType is { } result)
                    Visit(result);
            }
        }

        bound.ExceptWith(json);
        return bound;
    }

    /// <summary>
    /// The ids of the records that model binding binds member by member somewhere: a query
    /// object, an object of form members, and the objects in them. Unlike
    /// <see cref="BoundOnly"/>, a record a JSON payload uses as well is among them. A caller
    /// builds such a record for a query or a form, which never sends a member
    /// <see cref="FieldShape.IsSerializerOnly">only the serializer reads</see> (ADR 0042).
    /// </summary>
    public static IReadOnlySet<string> BoundMemberByMember(Model model)
    {
        var bound = new HashSet<string>(StringComparer.Ordinal);
        void Bound(TypeRef type, IReadOnlyList<RestQueryMember>? members)
        {
            if (type is NamedTypeRef named)
                bound.Add(named.Target.Value);
            foreach (var member in members ?? [])
                Bound(member.Type, member.Members);
        }

        foreach (var operation in model.Rest.SelectMany(r => r.Operations))
        {
            foreach (var parameter in operation.Parameters.Where(p => p.QueryMembers is not null))
                Bound(parameter.Type, parameter.QueryMembers);
            foreach (var field in operation.Form?.Fields.Where(f => f.Members is not null) ?? [])
                Bound(field.Type, field.Members);
        }

        return bound;
    }

    /// <summary>
    /// The fields of the record, with those of its bases, that a query object or a form object
    /// of it never sends although they are in its request shape: the
    /// <see cref="FieldShape.IsSerializerOnly">serializer-only</see> ones a JSON payload of the
    /// same record reads (ADR 0042). Empty for a type that is not a record.
    /// </summary>
    public IReadOnlyList<FieldShape> NotBound(TypeId id)
        => _byId.TryGetValue(id.Value, out var type) && type is RecordType record
            ? AllFields(record).Where(f => f.IsSerializerOnly && IsIn(f, TypeDirections.Sent)).ToList()
            : [];

    /// <summary>
    /// The field of the record, or of one of its bases, with the C# name
    /// <paramref name="name"/>; null where there is none or the type is no record.
    /// </summary>
    public FieldShape? Field(TypeId id, string name)
        => _byId.TryGetValue(id.Value, out var type) && type is RecordType record
            ? AllFields(record).FirstOrDefault(f => f.Name == name)
            : null;

    /// <summary>
    /// Whether the type is used in <paramref name="direction"/>. A type without a known
    /// direction is taken as used in both.
    /// </summary>
    public static bool IsUsedIn(TypeDefinition type, TypeDirections direction)
        => type.Directions == TypeDirections.None || (type.Directions & direction) == direction;

    /// <summary>
    /// Whether the type is a record that is in the model only because another record derives
    /// from it: no position names it, so it has no direction and no shape of its own. Its fields
    /// are part of the shapes of the records derived from it.
    /// </summary>
    public bool IsOnlyABase(TypeDefinition type)
        => type is RecordType && type.Directions == TypeDirections.None && _bases.Contains(type.Id.Value);

    /// <summary>
    /// The directions the record's fields cross the wire in: its own and those of every record
    /// derived from it, whose fields they are too.
    /// </summary>
    public TypeDirections DirectionsWithDerived(RecordType record)
    {
        var directions = record.Directions;
        var seen = new HashSet<string>(StringComparer.Ordinal) { record.Id.Value };
        var pending = new Queue<string>([record.Id.Value]);
        while (pending.Count > 0)
        {
            var id = pending.Dequeue();
            foreach (var derived in _byId.Values.OfType<RecordType>().Where(r => r.BaseType?.Value == id && seen.Add(r.Id.Value)))
            {
                directions |= derived.Directions;
                pending.Enqueue(derived.Id.Value);
            }
        }

        return directions;
    }

    /// <summary>
    /// One list of the fields of a record and its bases, given base-most first: a field of a
    /// name an earlier one has replaces it, in its place. A derived record redeclares a field
    /// where the server reads or writes the member otherwise for it than for the base.
    /// </summary>
    public static IReadOnlyList<FieldShape> Merge(IEnumerable<FieldShape> fields)
    {
        var merged = new List<FieldShape>();
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var field in fields)
        {
            if (index.TryGetValue(field.Name, out var at))
            {
                merged[at] = field;
            }
            else
            {
                index[field.Name] = merged.Count;
                merged.Add(field);
            }
        }

        return merged;
    }

    /// <summary>
    /// The type a request sends for a field with <see cref="FieldShape.IsSentAsText"/> (#315):
    /// <paramref name="type"/> with a <c>string</c> for every record or union of the model in it,
    /// also as the element of a collection and as the key or value of a dictionary. An enum stays
    /// what it is.
    /// </summary>
    /// <param name="type">The field's type.</param>
    /// <param name="isObject">Whether a type of the model is a record or a union.</param>
    public static TypeRef TextOf(TypeRef type, Func<TypeId, bool> isObject) => type switch
    {
        NamedTypeRef named when isObject(named.Target) => new PrimitiveRef(PrimitiveKind.String),
        ArrayTypeRef array => array with { Element = TextOf(array.Element, isObject) },
        ListTypeRef list => list with { Element = TextOf(list.Element, isObject) },
        MapTypeRef map => map with { Key = TextOf(map.Key, isObject), Value = TextOf(map.Value, isObject) },
        _ => type,
    };

    /// <summary>Whether the field is part of its record's shape for <paramref name="direction"/>.</summary>
    public static bool IsIn(FieldShape field, TypeDirections direction)
        => direction == TypeDirections.Sent ? field.IsReadByServer : field.IsWrittenByServer;

    /// <summary>Whether the field's key may be absent in a payload of <paramref name="direction"/>.</summary>
    public static bool IsOptionalIn(FieldShape field, TypeDirections direction)
        => direction == TypeDirections.Sent
            ? !field.IsRequired || (field.MayBeOmittedByServer && !field.IsExplicitlyRequired)
            : field.MayBeOmittedByServer;

    /// <summary>
    /// Whether the variant is one the server writes but does not read back (ADR 0042): a derived
    /// type listed without a discriminator. The server reads such a value as the base, so the
    /// variant is part of the union's response shape only. The base listed by itself is no such
    /// variant: it is read as what it is.
    /// </summary>
    public static bool IsReadAsTheBase(UnionType union, UnionVariant variant)
        => variant.DiscriminatorKind == DiscriminatorKind.None
           && variant.Target.Value + UnionIdSuffix != union.Id.Value;

    /// <summary>
    /// Whether the type a reference to <paramref name="id"/> means has a request shape that
    /// differs from its response shape and is used in both directions. The id of a polymorphic
    /// base means its union, as in a reference.
    /// </summary>
    public bool HasTwoShapes(TypeId id)
        => _twoShapes.Contains(Referenced(id.Value));

    /// <summary>What the name of a request shape has behind the type's name.</summary>
    public const string RequestSuffix = "Input";

    private Dictionary<string, string>? _requestNames;

    /// <summary>
    /// The name of the request shape of a type with two shapes: the type's name with
    /// <see cref="RequestSuffix"/>. Where the model has a type of that name already, or another
    /// request shape took it, one <c>_</c> is added behind it, and another, until the name is free
    /// (#293). The types are taken in the order of their ids, so the names are the same on every run.
    /// </summary>
    public string RequestName(TypeId id)
    {
        _requestNames ??= RequestNames();
        var referenced = Referenced(id.Value);
        return _requestNames.TryGetValue(referenced, out var name)
            ? name
            : (_byId.TryGetValue(referenced, out var type) ? type.Name : id.Value) + RequestSuffix;
    }

    private Dictionary<string, string> RequestNames()
    {
        // A record that is only a base is emitted by no adapter of two shapes, so its name is free.
        var taken = _byId.Values.Where(t => t is not PrimitiveType && !IsOnlyABase(t)).Select(t => t.Name).ToHashSet(StringComparer.Ordinal);
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var id in _twoShapes.Where(id => Referenced(id) == id).Order(StringComparer.Ordinal))
        {
            var name = _byId[id].Name + RequestSuffix;
            while (!taken.Add(name))
                name += "_";
            names[id] = name;
        }

        return names;
    }

    // The fields of the record and of its bases; RecordType.Fields holds only its own.
    private IEnumerable<FieldShape> AllFields(RecordType record)
    {
        var chain = new List<RecordType>();
        for (var current = record; current is not null && !chain.Contains(current);)
        {
            chain.Insert(0, current);
            current = current.BaseType is { } baseId && _byId.TryGetValue(baseId.Value, out var baseType) ? baseType as RecordType : null;
        }

        return Merge(chain.SelectMany(r => r.Fields));
    }

    private bool Differs(TypeDefinition type) => type switch
    {
        RecordType record => AllFields(record).Any(DiffersIn)
            || (record.AdditionalProperties is { } extra && RefersToTwoShapes(extra.ValueType)),
        UnionType union => union.Variants.Any(v => HasTwoShapes(v.Target) || IsReadAsTheBase(union, v)),
        AliasType alias => RefersToTwoShapes(alias.Target),
        _ => false,
    };

    private bool DiffersIn(FieldShape field)
        => IsIn(field, TypeDirections.Sent) != IsIn(field, TypeDirections.Received)
           || (IsIn(field, TypeDirections.Sent)
               && (IsOptionalIn(field, TypeDirections.Sent) != IsOptionalIn(field, TypeDirections.Received) || RefersToTwoShapes(field.Type)
                   // The server writes the numbers as strings or names and reads a number (ADR 0042).
                   || field.NumberFormat != NumberWireFormat.Number
                   // A request sends the text model binding reads, a response has the record (#315).
                   || field.IsSentAsText));

    private bool RefersToTwoShapes(TypeRef type) => type switch
    {
        NamedTypeRef named => HasTwoShapes(named.Target) || named.TypeArguments.Any(RefersToTwoShapes),
        ArrayTypeRef array => RefersToTwoShapes(array.Element),
        ListTypeRef list => RefersToTwoShapes(list.Element),
        MapTypeRef map => RefersToTwoShapes(map.Key) || RefersToTwoShapes(map.Value),
        _ => false,
    };

    private string Referenced(string id)
        => !id.EndsWith(UnionIdSuffix, StringComparison.Ordinal) && _byId.ContainsKey(id + UnionIdSuffix) ? id + UnionIdSuffix : id;
}
