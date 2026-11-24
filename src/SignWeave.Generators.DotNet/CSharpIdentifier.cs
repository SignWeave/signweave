namespace SignWeave.Generators.DotNet;

/// <summary>Names taken from the backend, as identifiers in generated C#.</summary>
internal static class CSharpIdentifier
{
    /// <summary>
    /// The name as it has to be written: with an <c>@</c> when it is a keyword. A backend may
    /// call a parameter <c>@event</c> or <c>@class</c>, and the model carries the bare name.
    /// </summary>
    public static string Escape(string name) => Keywords.Contains(name) ? "@" + name : name;

    /// <summary>
    /// A type's name as it has to be written. Besides the keywords, a few contextual keywords
    /// are no names for a type unless they are escaped: <c>file</c> (CS9056), <c>required</c>
    /// (CS9029), <c>scoped</c> (CS9062) and <c>record</c> (CS8860). As the name of a parameter
    /// or a member they need nothing.
    /// </summary>
    public static string EscapeTypeName(string name) => Keywords.Contains(name) || NoTypeNames.Contains(name) ? "@" + name : name;

    private static readonly HashSet<string> NoTypeNames = new(StringComparer.Ordinal) { "file", "required", "scoped", "record" };

    private static readonly HashSet<string> Keywords = new(StringComparer.Ordinal)
    {
        "abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char", "checked", "class", "const",
        "continue", "decimal", "default", "delegate", "do", "double", "else", "enum", "event", "explicit", "extern",
        "false", "finally", "fixed", "float", "for", "foreach", "goto", "if", "implicit", "in", "int", "interface",
        "internal", "is", "lock", "long", "namespace", "new", "null", "object", "operator", "out", "override", "params",
        "private", "protected", "public", "readonly", "ref", "return", "sbyte", "sealed", "short", "sizeof",
        "stackalloc", "static", "string", "struct", "switch", "this", "throw", "true", "try", "typeof", "uint", "ulong",
        "unchecked", "unsafe", "ushort", "using", "virtual", "void", "volatile", "while",

        // Contextual, but a keyword inside an async method, which every client method is.
        "await",
    };
}
