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
    /// The reserved words, also those of strict mode, which a module is in, and <c>await</c>,
    /// which a module reserves: no binding, no type and no type parameter can be called so (#173, #243).
    /// </summary>
    public static readonly IReadOnlySet<string> ReservedWords = new HashSet<string>(StringComparer.Ordinal)
    {
        "break", "case", "catch", "class", "const", "continue", "debugger", "default", "delete", "do", "else", "enum",
        "export", "extends", "false", "finally", "for", "function", "if", "import", "in", "instanceof", "new", "null",
        "return", "super", "switch", "this", "throw", "true", "try", "typeof", "var", "void", "while", "with",
        "implements", "interface", "let", "package", "private", "protected", "public", "static", "yield", "await",
    };

    /// <summary>What no type parameter can be called besides the reserved words: the built-in types and the type operators.</summary>
    private static readonly HashSet<string> NoTypeParameter = new(StringComparer.Ordinal)
    {
        "any", "unknown", "never", "number", "bigint", "boolean", "string", "symbol", "object", "undefined",
        "readonly", "keyof", "infer", "unique",
    };

    /// <summary>
    /// The identifier of a type parameter (#243): its name, with one more trailing underscore
    /// where the name without its trailing underscores is one TypeScript refuses (<c>in</c> is
    /// <c>in_</c>, <c>in_</c> is <c>in__</c>). It depends on the name only, so the declaration and
    /// every use agree, and no two type parameters get one name. A type parameter is the type's
    /// own: what is sent and what a caller writes stay as they are.
    /// </summary>
    public static string TypeParameter(string name)
    {
        var bare = name.TrimEnd('_');
        return ReservedWords.Contains(bare) || NoTypeParameter.Contains(bare) ? name + "_" : name;
    }

    /// <summary>
    /// Whether <paramref name="name"/> can stand unquoted as a property key and behind a dot.
    /// A reserved word can (<c>item.class</c>), so only the characters decide.
    /// </summary>
    public static bool IsIdentifier(string name)
        => name.Length > 0 && (char.IsLetter(name[0]) || name[0] is '_' or '$') && name.All(c => char.IsLetterOrDigit(c) || c is '_' or '$');

    /// <summary>The name as a property key of a type or an object literal: as it is, or quoted.</summary>
    public static string Key(string name) => IsIdentifier(name) ? name : Quoted(name);

    /// <summary>
    /// A method's name in an interface (#270). Every word is a method's name there except
    /// <c>new</c>, which makes a construct signature; quoted it is a method like any other, and a
    /// caller still writes <c>client.new()</c>.
    /// </summary>
    public static string MethodSignatureName(string name) => name == "new" ? Quoted(name) : Key(name);

    /// <summary>
    /// A method's name on a client object (#287): <c>then</c> gets a trailing underscore. An
    /// object with a <c>then</c> method is a thenable, so <c>await</c> calls it, and an
    /// <c>async</c> function that returns the client never resolves.
    /// </summary>
    public static string NotThenable(string name) => name == "then" ? "then_" : name;

    /// <summary>
    /// The key of a property of an object literal that holds a value (#270): <c>__proto__: value</c>,
    /// quoted or not, sets the object's prototype instead of a property; as a computed key it is
    /// a property.
    /// </summary>
    public static string LiteralPropertyKey(string name) => name == "__proto__" ? "[" + Quoted(name) + "]" : Key(name);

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
