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
    {
        var id = (owner as NamedTypeRef)?.Target;
        while (id is { } current && model.Types.OfType<RecordType>().FirstOrDefault(r => r.Id == current) is { } record)
        {
            if (record.Fields.FirstOrDefault(f => f.Name == field) is { } shape)
                return Of(shape);
            id = record.BaseType;
        }

        return CSharpIdentifier.Escape(field);
    }
}
