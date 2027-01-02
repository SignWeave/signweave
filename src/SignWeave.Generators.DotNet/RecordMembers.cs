using System.Runtime.CompilerServices;
using SignWeave.Core.IR;
using SignWeave.Generators.DotNet.Emitters;
using SignWeave.WireNaming;

namespace SignWeave.Generators.DotNet;

/// <summary>One property a generated record has, its own or an inherited one.</summary>
/// <param name="Field">The field it is for, with the property's type, null and name.</param>
/// <param name="IsInit">Whether it is an init property in the record's body; else it is a parameter of the record.</param>
/// <param name="IsOwn">Whether this record declares it; else a base does.</param>
/// <param name="Hidden">The property of the base it hides (<c>public new …</c>); null for any other.</param>
internal sealed record RecordMember(FieldShape Field, bool IsInit, bool IsOwn, RecordMember? Hidden = null)
{
    /// <summary>
    /// Whether the record's class does not send or receive the member, though its base does: an
    /// override with <c>[BindNever]</c>, or a getter-only one that hides the base's. The property
    /// is inherited, and nothing asks the caller for its value.
    /// </summary>
    public bool IsLeftOut { get; init; }

    /// <summary>Whether the record has a parameter for it.</summary>
    public bool IsParameter => !IsInit && !IsLeftOut;
}

/// <summary>
/// The properties of the generated records (#485). A backend's class can declare a member again
/// that its base has, by an <c>override</c> or a <c>new</c>, and then both records of the model
/// have a field for it. The derived C# record inherits the base's property, with its name and its
/// attributes, wherever that property can stand for the member. Where it cannot, because the
/// member has another type, another name on the wire or a null the base's has not, the record has
/// a property of its own that hides the base's, as in the backend.
/// </summary>
internal sealed class RecordMembers
{
    private const string UnionIdSuffix = ":union";

    private static readonly ConditionalWeakTable<Model, RecordMembers> Cache = new();

    private readonly Model _model;
    private readonly Dictionary<string, RecordType> _records;
    private readonly Dictionary<string, string> _baseOf = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IReadOnlyList<RecordMember>> _members = new(StringComparer.Ordinal);
    private readonly Lazy<HashSet<(string Record, string Field)>> _besides;
    private readonly HashSet<(string Record, string Field)> _init;
    private readonly TypeShapes _shapes;
    private readonly TypeNameResolver _names;
    private readonly HashSet<TypeId> _owned;

    private RecordMembers(Model model)
    {
        _model = model;
        _records = model.Types.OfType<RecordType>().ToDictionary(r => r.Id.Value, StringComparer.Ordinal);
        _shapes = TypeShapes.For(model);
        _names = TypeNameResolver.For(model);
        _owned = [.. model.Types.Select(t => t.Id)];

        // The base is the record's own: a variant of two unions (a variant of a variant that is a
        // union itself) derives from the nearer one, as in the backend, which System.Text.Json
        // requires of every type a [JsonDerivedType] lists (#67). Plain inheritance is the same (#92).
        foreach (var record in _records.Values)
        {
            if (record.BaseType is { } plainBase && _records.ContainsKey(plainBase.Value))
                _baseOf.TryAdd(record.Id.Value, plainBase.Value);
        }

        foreach (var union in model.Types.OfType<UnionType>())
        {
            // A base that lists itself is a variant of its own union, not its own base (#293).
            foreach (var variant in union.Variants.Where(v => v.Target.Value != Plain(union.Id.Value)))
                _baseOf.TryAdd(variant.Target.Value, Plain(union.Id.Value));
        }

        _init = InitProperties();
        _besides = new(() => _records.Keys.SelectMany(Besides).ToHashSet());
    }

    public static RecordMembers For(Model model) => Cache.GetValue(model, static m => new RecordMembers(m));

    /// <summary>The id of the record <paramref name="record"/> derives from in the client, or null.</summary>
    public string? BaseOf(TypeId record) => _baseOf.GetValueOrDefault(record.Value);

    /// <summary>Whether another record derives from <paramref name="record"/>.</summary>
    public bool IsBase(TypeId record) => _baseOf.ContainsValue(record.Value);

    /// <summary>
    /// The properties of the record: those of its base in their order, then its own. One that
    /// hides a property of the base has that one's place, so that no parameter moves.
    /// </summary>
    public IReadOnlyList<RecordMember> Of(TypeId record) => Of(record.Value, []);

    /// <summary>
    /// The property of <paramref name="owner"/>'s record for the member with the C# name
    /// <paramref name="field"/>; null where the record has none.
    /// </summary>
    public RecordMember? Property(TypeRef owner, string field)
        => owner is NamedTypeRef named ? Of(named.Target).FirstOrDefault(m => m.Field.Name == field) : null;

    /// <summary>
    /// What the record passes to the constructor of its base, in order. A property that hides the
    /// base's passes its value on where that has a place there, so that it is not lost for code
    /// that reads the base; else the base's property is at its default. Such an argument is named:
    /// by position, the constructor of a base with one parameter could be the one that copies it.
    /// </summary>
    public IReadOnlyList<string> BaseArguments(TypeId record)
    {
        if (BaseOf(record) is not { } baseId)
            return [];

        var own = Of(record).ToDictionary(m => m.Field.Name, StringComparer.Ordinal);
        return Of(new TypeId(baseId)).Where(m => m.IsParameter).Select(inherited =>
        {
            var member = own[inherited.Field.Name];
            var name = FieldNames.Of(inherited.Field);
            if (member is { IsOwn: false, IsLeftOut: false })
                return name;
            if (!member.IsParameter || !Converts(member.Field.Type, inherited.Field.Type))
                return $"{name}: default!";
            var withoutNull = member.Field.IsNullable && !inherited.Field.IsNullable;
            return $"{name}: {name}" + (!withoutNull ? "" : UrlValue.IsValueType(inherited.Field.Type, _model) ? " ?? default" : "!");
        }).ToList();
    }

    /// <summary>
    /// The default of each parameter of the record, in their order; null for one without. C#
    /// wants those with a default last, so only the run at the end has one.
    /// </summary>
    public IReadOnlyList<RecordDefaults.Default?> Defaults(TypeId record)
    {
        var parameters = Of(record).Where(m => m.IsParameter).ToList();
        // A null is left out of the JSON by an attribute of the property. An inherited one has it
        // where its parameter has the default in the record that declares it, and only there.
        var leftOutInBase = BaseOf(record) is { } baseId
            ? Of(new TypeId(baseId)).Where(m => m.IsParameter).Zip(Defaults(new TypeId(baseId))).Where(m => m.Second is { IsLeftOutWhenNull: true }).Select(m => m.First.Field.Name).ToHashSet(StringComparer.Ordinal)
            : [];
        var directions = _shapes.DirectionsWithDerived(_records[record.Value]);

        var defaults = new RecordDefaults.Default?[parameters.Count];
        for (var i = parameters.Count - 1; i >= 0; i--)
        {
            var (member, field) = (parameters[i], parameters[i].Field);
            var found = RecordDefaults.Of(field, directions, _model, _names);
            if (found is null
                || (found.IsLeftOutWhenNull && !member.IsOwn && !leftOutInBase.Contains(field.Name) && !(field.MayBeDroppedByServer && field.IsNullable))
                // The base's member is on the wire as well, and a number there is sent, whatever it is.
                || (member.Hidden is { Field: { IsNullable: false } hidden } && UrlValue.IsValueType(hidden.Type, _model) && WireName(hidden, record.Value) != WireName(field, record.Value)))
            {
                break;
            }
            defaults[i] = found;
        }
        return defaults;
    }

    /// <summary>
    /// Whether the property is not written where it is null: a text or an object that is never
    /// null by its type, in a record whose derived one hides it under another name in JSON. The
    /// derived one has both on the wire and one parameter for them. Where the base's has no value
    /// of it, its key is left out, and the server keeps its own.
    /// </summary>
    public bool IsLeftOutWithoutValue(TypeId record, FieldShape field)
        => !field.IsNullable && field.Type is not TypeParameterRef && !UrlValue.IsValueType(field.Type, _model) && _besides.Value.Contains((record.Value, field.Name));

    /// <summary>The properties of its bases that a record hides under another name in JSON, by the record that declares them.</summary>
    private IEnumerable<(string Record, string Field)> Besides(string record)
    {
        foreach (var member in Of(new TypeId(record)).Where(m => m is { IsOwn: true, Hidden: not null }))
        {
            for (var id = _baseOf.GetValueOrDefault(record); id is not null; id = _baseOf.GetValueOrDefault(id))
            {
                if (Of(new TypeId(id)).FirstOrDefault(m => m.IsOwn && m.Field.Name == member.Field.Name) is { } hidden && WireName(hidden.Field, id) != WireName(member.Field, record))
                    yield return (id, member.Field.Name);
            }
        }
    }

    /// <summary>
    /// Whether the serializer must not make the record with its parameters. Where a class hides a
    /// member under another name in JSON, the serializer has two properties of one C# name. It
    /// gives each parameter to the property of its name and type, and throws where that is two.
    /// Such a record has a constructor without parameters for it.
    /// </summary>
    public bool NeedsConstructorForJson(TypeId record)
    {
        if (!Of(record).Any(m => m.IsParameter))
            return false;
        var seen = new List<(FieldShape Field, string WireName)>();
        for (var id = record.Value; id is not null; id = _baseOf.GetValueOrDefault(id))
        {
            foreach (var field in Of(new TypeId(id)).Where(m => m.IsOwn).Select(m => m.Field))
            {
                var wireName = WireName(field, id);
                if (seen.Any(s => s.Field.Name == field.Name && s.WireName != wireName && MayBeOneType(s.Field, field)))
                    return true;
                seen.Add((field, wireName));
            }
        }
        return false;
    }

    /// <summary>Whether the two properties can have one type at run time, where a null of a text or an object is no part of it.</summary>
    private bool MayBeOneType(FieldShape one, FieldShape other)
        => HasTypeParameter(one.Type) || HasTypeParameter(other.Type)
            || (Render(one.Type).Replace("?", "", StringComparison.Ordinal) == Render(other.Type).Replace("?", "", StringComparison.Ordinal)
                && (one.IsNullable == other.IsNullable || !UrlValue.IsValueType(one.Type, _model)));

    private static bool HasTypeParameter(TypeRef type) => type switch
    {
        TypeParameterRef => true,
        NamedTypeRef named => named.TypeArguments.Any(HasTypeParameter),
        ArrayTypeRef array => HasTypeParameter(array.Element),
        ListTypeRef list => HasTypeParameter(list.Element),
        MapTypeRef map => HasTypeParameter(map.Key) || HasTypeParameter(map.Value),
        _ => false,
    };

    private IReadOnlyList<RecordMember> Of(string id, HashSet<string> around)
    {
        if (_members.TryGetValue(id, out var known))
            return known;
        if (!_records.TryGetValue(id, out var record) || !around.Add(id))
            return [];

        var members = _baseOf.TryGetValue(id, out var baseId)
            ? Of(baseId, around).Select(m => m with { IsOwn = false, Hidden = null }).ToList()
            : [];
        var directions = _shapes.DirectionsWithDerived(record);
        foreach (var field in record.Fields)
        {
            var at = members.FindIndex(m => m.Field.Name == field.Name);
            if (!Crosses(field, directions))
            {
                if (at >= 0 && !members[at].IsInit)
                    members[at] = members[at] with { IsLeftOut = true };
                continue;
            }

            var isInit = _init.Contains((id, field.Name));
            // The caller may leave an init property out, so it always has a null (#293).
            var declared = isInit ? field with { IsNullable = true } : field;
            if (at < 0)
                members.Add(new RecordMember(declared, isInit, IsOwn: true));
            else if (members[at].IsLeftOut || !Holds(members[at], declared, isInit, id, directions))
                // Under the name of the property it hides, whatever a [ClientRename] on either says:
                // two properties of one wire name are refused by the serializer.
                members[at] = new RecordMember(declared with { ClientName = members[at].Field.ClientName }, isInit, IsOwn: true, Hidden: members[at]);
            else
                // The base's property, with what the class says of its value: whether a request needs it, and its default.
                members[at] = members[at] with
                {
                    Field = members[at].Field with
                    {
                        IsRequired = declared.IsRequired,
                        IsExplicitlyRequired = declared.IsExplicitlyRequired,
                        MayBeOmittedByServer = declared.MayBeOmittedByServer,
                        DefaultValue = declared.DefaultValue,
                        XmlDoc = declared.XmlDoc ?? members[at].Field.XmlDoc,
                    },
                };
        }

        return _members[id] = members;
    }

    /// <summary>
    /// Whether the property of a base can have every value of the member a derived record declares
    /// again, and the serializer reads and writes it alike. Its attributes say under which name it
    /// does, how an enum and the numbers are written, which a class can change for the members it
    /// inherits (ADR 0042), and whether a null stands for a missing key (<see cref="RecordDefaults"/>).
    /// </summary>
    private bool Holds(RecordMember inherited, FieldShape declared, bool isInit, string record, TypeDirections directions)
        => Render(inherited.Field.Type) == Render(declared.Type) && (inherited.Field.IsNullable || !declared.IsNullable)
            && inherited.Field.EnumWireFormat == declared.EnumWireFormat && inherited.Field.NumberFormat == declared.NumberFormat
            && WireName(inherited.Field, record) == WireName(declared, record)
            && (isInit || inherited.IsInit || !inherited.Field.IsNullable || directions == TypeDirections.Received
                || TypeShapes.IsOptionalIn(inherited.Field, TypeDirections.Sent) == TypeShapes.IsOptionalIn(declared, TypeDirections.Sent));

    /// <summary>The name of the member in the JSON of the record.</summary>
    private string WireName(FieldShape field, string record)
        => field.WireName ?? JsonNaming.Apply(field.Name, _model.Serialization.Of(_records[record]).PropertyNaming);

    /// <summary>Whether C# converts <paramref name="from"/> to <paramref name="to"/>: to <c>object</c>, or to a record it derives from.</summary>
    private bool Converts(TypeRef from, TypeRef to)
    {
        var target = Render(to);
        if (target == "object")
            return true;
        for (var id = from is NamedTypeRef named ? Plain(named.Target.Value) : null; id is not null; id = _baseOf.GetValueOrDefault(id))
        {
            if (_names.Resolve(new TypeId(id)) == target)
                return true;
        }
        return Render(from) == target;
    }

    private string Render(TypeRef type) => CSharpTypeRenderer.Render(type, _names, _owned);

    /// <summary>
    /// Whether the record's own field is a property of the emitted record (ADR 0033): every one is,
    /// unless the record is used in one direction only. A base's fields cross the wire in every
    /// direction its derived records do, so what it leaves out no derived record inherits.
    /// </summary>
    private static bool Crosses(FieldShape field, TypeDirections directions) => directions switch
    {
        TypeDirections.Sent => field.IsReadByServer,
        TypeDirections.Received => field.IsWrittenByServer,
        _ => true,
    };

    /// <summary>
    /// The fields that are init properties instead of parameters (#293, ADR 0042), as (record
    /// id, field name). They are the fields model binding never sets, in a record that a query
    /// or a form sends member by member, and in each of its bases. Only a JSON body of the record
    /// has them. As parameters they would be demanded where the record is the query or the form,
    /// and a call that gave the record's other members would no longer compile. A base has them
    /// as init properties too: a derived record inherits an init property and does not pass it on.
    /// </summary>
    private HashSet<(string Record, string Field)> InitProperties()
    {
        var records = new HashSet<string>(StringComparer.Ordinal);
        foreach (var bound in TypeShapes.BoundMemberByMember(_model))
        {
            for (var id = bound; id is not null && records.Add(id); id = _baseOf.GetValueOrDefault(id))
            {
            }
        }

        var found = new HashSet<(string, string)>();
        foreach (var id in records)
        {
            if (!_records.TryGetValue(id, out var record))
                continue;
            foreach (var field in record.Fields.Where(f => f.IsSerializerOnly))
                found.Add((id, field.Name));
        }

        // A field that earlier versions did not have (#315) is no parameter: a call by position, a
        // deconstruction and a call with named arguments stay what they were.
        foreach (var record in _records.Values)
        {
            foreach (var field in record.Fields.Where(f => f.IsAddedForText))
                found.Add((record.Id.Value, field.Name));
        }
        return found;
    }

    /// <summary>The id of the record a union's id stands for.</summary>
    private static string Plain(string id)
        => id.EndsWith(UnionIdSuffix, StringComparison.Ordinal) ? id[..^UnionIdSuffix.Length] : id;
}
