using SignWeave.Core.IR;

namespace SignWeave.Generators.TypeScript.Emitters;

/// <summary>
/// The TypeScript property a member of a query object is read from (ADR 0031). A member names a
/// field of its record by the C# name; the generated interface has it under its wire name.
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
    /// field's wire name. The field is the record's own or one of a base's.
    /// </summary>
    public string PropertyName(TypeRef owner, string field)
    {
        var id = (owner as NamedTypeRef)?.Target;
        while (id is { } current && _records.TryGetValue(current, out var record))
        {
            if (record.Fields.FirstOrDefault(f => f.Name == field) is { } shape)
                return Naming.FieldName(shape, _propertyNaming);
            id = record.BaseType;
        }

        // A model built by hand may list a member without its field; the policy still names it.
        return Naming.Apply(field, _propertyNaming);
    }
}
