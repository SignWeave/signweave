using SignWeave.Core.IR;

namespace SignWeave.Generators.DotNet;

/// <summary>
/// The name a field has as a property of its generated record: its client name where a
/// <c>[ClientRename]</c> gives it one (#56), else its own; with an <c>@</c> where that is a
/// keyword (#235).
/// </summary>
internal static class FieldNames
{
    public static string Of(FieldShape field) => CSharpIdentifier.Escape(field.ClientName ?? field.Name);

    /// <summary>
    /// The property of <paramref name="owner"/>'s record that holds the field with the C# name
    /// <paramref name="field"/>, which is the record's own or one of a base's.
    /// </summary>
    public static string Of(TypeRef owner, string field, Model model)
        => Declared(owner, field, model).FirstOrDefault().Field is { } shape ? Of(shape) : CSharpIdentifier.Escape(field);

    /// <summary>
    /// The field of a base whose property <paramref name="owner"/>'s record has for a field it
    /// declares again: an inherited property is the base's, also where the backend hides it with
    /// one of another type or null (<c>new</c>). Null where only one record has the field.
    /// </summary>
    public static FieldShape? Inherited(TypeRef owner, string field, Model model)
    {
        var declared = Declared(owner, field, model);
        if (declared.Count < 2)
            return null;

        // A base that is only ever sent has no property for what the server never reads (ADR 0033).
        var shapes = TypeShapes.For(model);
        return declared.Last(d => d.Field.IsReadByServer || shapes.DirectionsWithDerived(d.Record).HasFlag(TypeDirections.Received) || d == declared[0]).Field;
    }

    /// <summary>The field in the record and in its bases, the record's own first.</summary>
    private static List<(RecordType Record, FieldShape Field)> Declared(TypeRef owner, string field, Model model)
    {
        var declared = new List<(RecordType Record, FieldShape Field)>();
        var id = (owner as NamedTypeRef)?.Target;
        while (id is { } current && model.Types.OfType<RecordType>().FirstOrDefault(r => r.Id == current) is { } record)
        {
            declared.AddRange(record.Fields.Where(f => f.Name == field).Select(f => (record, f)));
            id = record.BaseType;
        }
        return declared;
    }
}
