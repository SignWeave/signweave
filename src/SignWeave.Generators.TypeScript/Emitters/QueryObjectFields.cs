using SignWeave.Core.IR;

namespace SignWeave.Generators.TypeScript.Emitters;

/// <summary>
/// What the TypeScript client needs to read the members of a query object (ADR 0031): the
/// property a member is read from.
/// </summary>
internal sealed class QueryObjectFields
{
    private readonly Dictionary<TypeId, RecordType> _records;
    private readonly NamingConvention _propertyNaming;

    public QueryObjectFields(Model model)
    {
        _records = model.Types.OfType<RecordType>().ToDictionary(r => r.Id);
        _propertyNaming = model.Serialization.Rest.PropertyNaming;
    }

    /// <summary>
    /// The name of <paramref name="field"/> in the interface of <paramref name="owner"/>: the
    /// field's wire name. A member names a field of its record by the C# name. The field is the
    /// record's own or one of a base's.
    /// </summary>
    public string PropertyName(TypeRef owner, string field)
        => Shape(owner, field) is { } shape
            ? Naming.FieldName(shape, _propertyNaming)
            // A model built by hand may list a member without its field; the policy still names it.
            : Naming.Apply(field, _propertyNaming);

    /// <summary>
    /// Whether the member is a collection the request has to carry (#275): the server refuses a
    /// request without its key, which is all an empty collection would be in a query or a form.
    /// </summary>
    public static bool MustNotBeEmpty(RestQueryMember member)
        => member is { IsRefusedWithoutKey: true, Type: ListTypeRef or ArrayTypeRef };

    /// <summary>What the doc comment of such a member says (#275).</summary>
    public const string NonEmptyNote =
        "Must not be empty: an empty collection cannot be sent in a query or a form, and the server requires the key. The client throws a RangeError for an empty one.";

    /// <summary>
    /// The fields of the model's records that are such a collection in a query object, as
    /// (record id, field name): the record the operation names and the record that declares the field.
    /// </summary>
    public static HashSet<(string Record, string Field)> NonEmptyFields(Model model)
    {
        var records = model.Types.OfType<RecordType>().ToDictionary(r => r.Id.Value, StringComparer.Ordinal);
        var found = new HashSet<(string, string)>();
        void Visit(IReadOnlyList<RestQueryMember> members, TypeRef owner)
        {
            foreach (var member in members)
            {
                if (member.Members is { } nested)
                {
                    Visit(nested, member.Type);
                    continue;
                }
                if (!MustNotBeEmpty(member) || owner is not NamedTypeRef named)
                    continue;
                for (var id = named.Target.Value; records.TryGetValue(id, out var record); id = record.BaseType?.Value ?? "")
                {
                    found.Add((id, member.Field));
                    if (record.Fields.Any(f => f.Name == member.Field))
                        break;
                }
            }
        }
        foreach (var op in model.Rest.SelectMany(r => r.Operations))
        {
            foreach (var p in op.Parameters)
            {
                if (p.QueryMembers is { } members)
                    Visit(members, p.Type);
            }
            // An object in a form, sent member by member (#294).
            foreach (var field in op.Form?.Fields ?? [])
            {
                if (field.Members is { } members)
                    Visit(members, field.Type);
            }
        }
        return found;
    }

    /// <summary>The field the member names, the record's own or one of a base's.</summary>
    private FieldShape? Shape(TypeRef owner, string field)
    {
        var id = (owner as NamedTypeRef)?.Target;
        while (id is { } current && _records.TryGetValue(current, out var record))
        {
            if (record.Fields.FirstOrDefault(f => f.Name == field) is { } shape)
                return shape;
            id = record.BaseType;
        }
        return null;
    }
}
