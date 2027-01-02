using SignWeave.Core.IR;
using SignWeave.Generators.DotNet.Emitters;

namespace SignWeave.Generators.DotNet;

/// <summary>
/// Keeps the null of a <c>T?</c> in a generic type of the backend with <c>where T : struct</c>
/// (#477). There <c>T?</c> is <c>Nullable&lt;T&gt;</c>. In a record without the constraint it is
/// <c>T</c> itself for a value type, which reads no null and sends a default in its place.
/// <list type="bullet">
///   <item>The record gets the constraint where every type argument is a value type in the
///   client as well: <see cref="TypeParameter.IsValueType"/> stays set.</item>
///   <item>The constraint refuses an argument that is no value type in the client: a struct of
///   the backend, which is a record class there, or a type that is an <c>object</c>
///   (<c>DayOfWeek</c>). A parameter that gets one anywhere loses the constraint, and its other
///   arguments become nullable: <c>Span&lt;DateOnly?&gt;</c>, whose <c>T?</c> is
///   <c>DateOnly?</c>. Not where the parameter is the key of a dictionary: System.Text.Json
///   reads no <c>Dictionary&lt;Guid?, …&gt;</c>, and a null of the <c>T?</c> is lost there.</item>
///   <item>A parameter that is never used as <c>T?</c> needs neither and gets no constraint.</item>
/// </list>
/// </summary>
internal sealed class ValueTypeParameters
{
    private readonly Model _model;
    private readonly Dictionary<string, RecordType> _records;
    private readonly HashSet<(string Record, string Parameter)> _constrained = [];
    private readonly HashSet<(string Record, string Parameter)> _unconstrained = [];
    private readonly HashSet<(string Record, string Parameter)> _keys = [];

    private ValueTypeParameters(Model model)
    {
        _model = model;
        _records = model.Types.OfType<RecordType>().ToDictionary(r => r.Id.Value, StringComparer.Ordinal);
    }

    /// <summary>The model as the .NET client writes it; the same model where no type parameter is concerned.</summary>
    public static Model Apply(Model model)
        => model.Types.OfType<RecordType>().Any(r => r.TypeParameters.Any(p => p.IsValueType)) ? new ValueTypeParameters(model).Apply() : model;

    private Model Apply()
    {
        FindUsedAsNullable();
        FindRefused();
        FindKeys();

        return _model with
        {
            Types = _model.Types.Select(t => t is RecordType record ? Apply(record) : t).ToList(),
            Rest = _model.Rest.Select(r => r with { Operations = r.Operations.Select(Apply).ToList() }).ToList(),
            Hubs = _model.Hubs.Select(h => h with
            {
                ServerMethods = h.ServerMethods.Select(Apply).ToList(),
                ReceiverMethods = h.ReceiverMethods.Select(Apply).ToList(),
            }).ToList(),
        };
    }

    /// <summary>The parameters with a <c>T?</c>, in their record or in a record they are passed on to.</summary>
    private void FindUsedAsNullable()
    {
        bool found;
        do
        {
            found = false;
            foreach (var record in _records.Values)
            {
                foreach (var parameter in record.TypeParameters.Where(p => p.IsValueType && !_constrained.Contains((record.Id.Value, p.Name))))
                {
                    if (Parts(record).Any(part => IsUsedAsNullable(part.Type, part.IsNullable, parameter.Name)))
                        found |= _constrained.Add((record.Id.Value, parameter.Name));
                }
            }
        }
        while (found);
    }

    private bool IsUsedAsNullable(TypeRef type, bool nullable, string parameter) => type switch
    {
        TypeParameterRef own => nullable && own.Name == parameter,
        ListTypeRef list => IsUsedAsNullable(list.Element, list.ElementNullable, parameter),
        ArrayTypeRef array => IsUsedAsNullable(array.Element, array.ElementNullable, parameter),
        MapTypeRef map => IsUsedAsNullable(map.Key, false, parameter) || IsUsedAsNullable(map.Value, map.ValueNullable, parameter),
        NamedTypeRef named => named.TypeArguments
            .Select((argument, i) => IsUsedAsNullable(
                argument, named.NullableArguments.Contains(i) || (ParameterAt(named, i) is { } p && _constrained.Contains(p)), parameter))
            .Any(used => used),
        _ => false,
    };

    /// <summary>The parameters that are the key of a dictionary, in their record or in a record they are passed on to.</summary>
    private void FindKeys()
    {
        bool found;
        do
        {
            found = false;
            foreach (var record in _records.Values)
            {
                foreach (var parameter in record.TypeParameters.Where(p => !_keys.Contains((record.Id.Value, p.Name))))
                {
                    if (Parts(record).Any(part => IsKey(part.Type, parameter.Name, isKey: false)))
                        found |= _keys.Add((record.Id.Value, parameter.Name));
                }
            }
        }
        while (found);
    }

    private bool IsKey(TypeRef type, string parameter, bool isKey) => type switch
    {
        TypeParameterRef own => isKey && own.Name == parameter,
        ListTypeRef list => IsKey(list.Element, parameter, isKey: false),
        ArrayTypeRef array => IsKey(array.Element, parameter, isKey: false),
        MapTypeRef map => IsKey(map.Key, parameter, isKey: true) || IsKey(map.Value, parameter, isKey: false),
        NamedTypeRef named => named.TypeArguments
            .Select((argument, i) => IsKey(argument, parameter, isKey: ParameterAt(named, i) is { } p && _keys.Contains(p)))
            .Any(key => key),
        _ => false,
    };

    /// <summary>Takes the constraint from every parameter that gets an argument it would refuse.</summary>
    private void FindRefused()
    {
        var references = _records.Values.SelectMany(r => Parts(r).Select(p => (p.Type, Record: (string?)r.Id.Value)))
            .Concat(Signatures().Select(t => (Type: t, Record: (string?)null)))
            .SelectMany(r => Named(r.Type).Select(named => (Named: named, r.Record)))
            .Where(r => r.Named.TypeArguments.Count > 0)
            .ToList();
        bool found;
        do
        {
            found = false;
            foreach (var (named, record) in references)
            {
                for (var i = 0; i < named.TypeArguments.Count; i++)
                {
                    if (ParameterAt(named, i) is { } parameter && !IsValueType(named.TypeArguments[i], record) && _constrained.Remove(parameter))
                        found = _unconstrained.Add(parameter);
                }
            }
        }
        while (found);
    }

    /// <summary>Whether the argument is a value type in the client, in the record that names it.</summary>
    private bool IsValueType(TypeRef argument, string? record)
        => argument is TypeParameterRef own ? record is not null && _constrained.Contains((record, own.Name)) : UrlValue.IsValueType(argument, _model);

    private (string Record, string Parameter)? ParameterAt(NamedTypeRef named, int index)
        => _records.TryGetValue(named.Target.Value, out var record) && index < record.TypeParameters.Count
            ? (record.Id.Value, record.TypeParameters[index].Name)
            : null;

    private static IEnumerable<(TypeRef Type, bool IsNullable)> Parts(RecordType record)
        => record.Fields.Select(f => (f.Type, f.IsNullable))
            .Concat(record.AdditionalProperties is { } extra ? [(extra.ValueType, false)] : []);

    private IEnumerable<TypeRef> Signatures()
        => _model.Rest.SelectMany(r => r.Operations).SelectMany(op => op.Parameters.Select(p => p.Type)
                .Concat(op.Body is { } body ? [body.Type] : [])
                .Concat(op.Form?.Fields.Select(f => f.Type) ?? [])
                .Concat(op.Responses.SelectMany(r => r.BodyTypes)))
            .Concat(_model.Hubs.SelectMany(h => h.ServerMethods.Concat(h.ReceiverMethods)).SelectMany(m => m.Parameters.Select(p => p.Type)
                .Concat(m.ReturnType is { } result ? [result] : [])));

    private static IEnumerable<NamedTypeRef> Named(TypeRef type) => type switch
    {
        NamedTypeRef named => named.TypeArguments.SelectMany(Named).Prepend(named),
        ListTypeRef list => Named(list.Element),
        ArrayTypeRef array => Named(array.Element),
        MapTypeRef map => Named(map.Key).Concat(Named(map.Value)),
        _ => [],
    };

    private RecordType Apply(RecordType record) => record with
    {
        TypeParameters = record.TypeParameters.Select(p => p with { IsValueType = _constrained.Contains((record.Id.Value, p.Name)) }).ToList(),
        Fields = record.Fields.Select(f => f with { Type = Apply(f.Type, record.Id.Value) }).ToList(),
        AdditionalProperties = record.AdditionalProperties is { } extra ? extra with { ValueType = Apply(extra.ValueType, record.Id.Value) } : null,
    };

    private RestOperation Apply(RestOperation operation) => operation with
    {
        Parameters = operation.Parameters.Select(p => Apply(p.Type) is var type ? p with { Type = type, QueryMembers = Apply(p.QueryMembers, type) } : p).ToList(),
        Body = operation.Body is { } body ? body with { Type = Apply(body.Type) } : null,
        Form = operation.Form is { } form
            ? form with { Fields = form.Fields.Select(f => Apply(f.Type) is var type ? f with { Type = type, Members = Apply(f.Members, type) } : f).ToList() }
            : null,
        Responses = operation.Responses.Select(r => r with
        {
            BodyTypes = r.BodyTypes.Select(t => Apply(t)).ToList(),
            Forms = r.Forms?.Select(f => f with { Type = Apply(f.Type) }).ToList(),
        }).ToList(),
    };

    private HubMethod Apply(HubMethod method) => method with
    {
        Parameters = method.Parameters.Select(p => p with { Type = Apply(p.Type) }).ToList(),
        ReturnType = method.ReturnType is { } result ? Apply(result) : null,
    };

    private TypeRef Apply(TypeRef type, string? record = null) => type switch
    {
        ListTypeRef list => list with { Element = Apply(list.Element, record) },
        ArrayTypeRef array => array with { Element = Apply(array.Element, record) },
        MapTypeRef map => map with { Key = Apply(map.Key, record), Value = Apply(map.Value, record) },
        NamedTypeRef { TypeArguments.Count: > 0 } named => named with
        {
            TypeArguments = named.TypeArguments.Select(a => Apply(a, record)).ToList(),
            NullableArguments = Enumerable.Range(0, named.TypeArguments.Count).Where(i => named.NullableArguments.Contains(i) || BecomesNullable(named, i, record)).ToList(),
        },
        _ => type,
    };

    private bool BecomesNullable(NamedTypeRef named, int index, string? record)
        => ParameterAt(named, index) is { } parameter && _unconstrained.Contains(parameter) && !_keys.Contains(parameter) && IsValueType(named.TypeArguments[index], record);

    /// <summary>
    /// The members a query or a form sends of an object. Their types are written for the object's
    /// own type arguments, so what is declared as <c>T</c> there, at any depth
    /// (<c>Limits&lt;T&gt;</c>, <c>Dictionary&lt;string, List&lt;T&gt;&gt;</c>), is nullable where
    /// the argument became nullable.
    /// </summary>
    /// <param name="members">The members.</param>
    /// <param name="owner">The object's type, as the client has it.</param>
    private IReadOnlyList<RestQueryMember>? Apply(IReadOnlyList<RestQueryMember>? members, TypeRef owner)
        => members?.Select(m =>
        {
            var type = Apply(m.Type);
            var nullable = m.IsNullable;
            if (owner is NamedTypeRef named && Declared(named, m.Field) is { } declared)
            {
                type = WithNullsOfArguments(type, declared, named);
                nullable = IsNullable(nullable, declared, named);
            }
            return m with { Type = type, IsNullable = nullable, Members = Apply(m.Members, type) };
        }).ToList();

    private TypeRef WithNullsOfArguments(TypeRef type, TypeRef declared, NamedTypeRef owner) => (type, declared) switch
    {
        (ListTypeRef list, ListTypeRef of) => list with
        {
            Element = WithNullsOfArguments(list.Element, of.Element, owner),
            ElementNullable = IsNullable(list.ElementNullable, of.Element, owner),
        },
        (ArrayTypeRef array, ArrayTypeRef of) => array with
        {
            Element = WithNullsOfArguments(array.Element, of.Element, owner),
            ElementNullable = IsNullable(array.ElementNullable, of.Element, owner),
        },
        (MapTypeRef map, MapTypeRef of) => map with
        {
            Value = WithNullsOfArguments(map.Value, of.Value, owner),
            ValueNullable = IsNullable(map.ValueNullable, of.Value, owner),
        },
        (NamedTypeRef named, NamedTypeRef of) when named.Target == of.Target => named with
        {
            TypeArguments = named.TypeArguments.Zip(of.TypeArguments, (argument, declaredArgument) => WithNullsOfArguments(argument, declaredArgument, owner)).ToList(),
            NullableArguments = Enumerable.Range(0, named.TypeArguments.Count)
                .Where(i => IsNullable(named.NullableArguments.Contains(i), of.TypeArguments[i], owner)).ToList(),
        },
        _ => type,
    };

    /// <summary>
    /// Whether a value declared as <paramref name="declared"/> in <paramref name="owner"/> is
    /// nullable in the client. For a parameter of the owner it is where the argument is, and it is
    /// not where the <c>T?</c> of a parameter without its constraint is the value type itself.
    /// </summary>
    private bool IsNullable(bool nullable, TypeRef declared, NamedTypeRef owner)
    {
        if (declared is not TypeParameterRef own)
            return nullable;
        var index = Enumerable.Range(0, owner.TypeArguments.Count).FirstOrDefault(i => ParameterAt(owner, i)?.Parameter == own.Name, -1);
        if (index < 0)
            return nullable;
        return owner.NullableArguments.Contains(index)
            || (nullable && !(_unconstrained.Contains((owner.Target.Value, own.Name)) && IsValueType(owner.TypeArguments[index], null)));
    }

    private TypeRef? Declared(NamedTypeRef owner, string field)
        => _records.GetValueOrDefault(owner.Target.Value)?.Fields.FirstOrDefault(f => f.Name == field)?.Type;
}
