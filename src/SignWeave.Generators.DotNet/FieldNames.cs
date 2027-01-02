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
}
