using System.Text;

namespace SignWeave.Generators.TypeScript;

/// <summary>
/// How a name the backend decides is written into TypeScript source: a wire name, a query key,
/// a form key or a discriminator can be any text (<c>x-id</c>, <c>1st</c>, <c>a"b</c>), not only
/// an identifier (#210).
/// </summary>
internal static class TsSyntax
{
    /// <summary>
    /// Whether <paramref name="name"/> can stand unquoted as a property key and behind a dot.
    /// A reserved word can (<c>item.class</c>), so only the characters decide.
    /// </summary>
    public static bool IsIdentifier(string name)
        => name.Length > 0 && (char.IsLetter(name[0]) || name[0] is '_' or '$') && name.All(c => char.IsLetterOrDigit(c) || c is '_' or '$');

    /// <summary>The name as a property key of a type or an object literal: as it is, or quoted.</summary>
    public static string Key(string name) => IsIdentifier(name) ? name : Quoted(name);

    /// <summary>The access of the property behind an expression: <c>.name</c> or <c>["na-me"]</c>.</summary>
    public static string Access(string name) => IsIdentifier(name) ? "." + name : "[" + Quoted(name) + "]";

    /// <summary>The same behind an optional chain: <c>?.name</c> or <c>?.["na-me"]</c>.</summary>
    public static string OptionalAccess(string name) => IsIdentifier(name) ? "?." + name : "?.[" + Quoted(name) + "]";

    /// <summary>The text as a TypeScript string literal.</summary>
    public static string Quoted(string text)
    {
        var sb = new StringBuilder("\"");
        foreach (var c in text)
        {
            sb.Append(c switch
            {
                '\\' => "\\\\",
                '"' => "\\\"",
                '\n' => "\\n",
                '\r' => "\\r",
                '\t' => "\\t",
                // Control characters, and the two line separators a JavaScript string literal cannot hold.
                _ when char.IsControl(c) || c is (char)0x2028 or (char)0x2029 => "\\" + $"u{(int)c:x4}",
                _ => c.ToString(),
            });
        }
        return sb.Append('"').ToString();
    }
}
