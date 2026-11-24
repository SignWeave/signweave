using System.Text;
using SignWeave.Core.IR;

namespace SignWeave.Generators.TypeScript.Emitters;

/// <summary>
/// What the TypeScript client needs to read the members of a query object (ADR 0031): the
/// property a member is read from, and the conversion of a byte array.
/// </summary>
internal sealed class QueryObjectFields
{
    /// <summary>The name of the function that writes a byte array; a parameter of that name would hide it.</summary>
    public const string Base64Function = "__base64";

    private readonly Dictionary<TypeId, RecordType> _records;
    private readonly NamingConvention _propertyNaming;
    private bool _usesBase64;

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

    /// <summary>
    /// The expression that writes a <c>byte[]</c> member as the one Base64 value model binding
    /// reads (ADR 0029). <paramref name="path"/> names the member in an error.
    /// </summary>
    public string Base64(string path, string value)
    {
        _usesBase64 = true;
        return $"{Base64Function}(\"{path.Replace("\\", "\\\\").Replace("\"", "\\\"")}\", {value})";
    }

    /// <summary>Emits the function <see cref="Base64"/> calls, when it was asked for.</summary>
    public void AppendDeclarations(StringBuilder sb)
    {
        if (!_usesBase64)
            return;

        // TypeScript has a byte[] as number[], which can hold what a byte cannot. Such a value is
        // refused before the request, like a path value that is never a route value (ADR 0030).
        sb.Append($$"""
            /**
             * A byte array as the one Base64 value model binding reads (ADR 0029). Throws a RangeError
             * for an element that is no byte. Needs the global btoa (browsers, Node.js 16 and later).
             */
            function {{Base64Function}}(name: string, bytes: readonly number[]): string {
                let binary = "";
                for (const byte of bytes) {
                    if (!Number.isInteger(byte) || byte < 0 || byte > 255)
                        throw new RangeError(`The query value '${name}' must be bytes, whole numbers from 0 to 255, but has ${String(byte)}.`);
                    binary += String.fromCharCode(byte);
                }
                return btoa(binary);
            }


            """.ReplaceLineEndings("\n"));
    }
}
