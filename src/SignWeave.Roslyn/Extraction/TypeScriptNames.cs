using SignWeave.Core.IR;

namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// The names TypeScript does not allow where the TypeScript family declares a type (#243). The
/// lists are what <c>tsc</c> refuses under the repository's settings, in a module, which is in
/// strict mode.
/// </summary>
internal static class TypeScriptNames
{
    /// <summary>What the TypeScript family declares for a type besides its type.</summary>
    [Flags]
    public enum Declaration
    {
        /// <summary>An interface: a record.</summary>
        None = 0,

        /// <summary>
        /// A <c>const</c> of the member names: an integer enum. A string enum has one as well
        /// (#370), but not under a name strict mode gives no const: it keeps the type alone
        /// there, as before, so such a name stays valid for it.
        /// </summary>
        Const = 1,

        /// <summary>A type alias: an enum, a union, an alias.</summary>
        Alias = 2,
    }

    /// <summary>The reserved words, also those of strict mode, and <c>await</c>, which a module reserves.</summary>
    public static readonly HashSet<string> ReservedWords = new(StringComparer.Ordinal)
    {
        "break", "case", "catch", "class", "const", "continue", "debugger", "default", "delete", "do", "else", "enum", "export",
        "extends", "false", "finally", "for", "function", "if", "import", "in", "instanceof", "new", "null", "return", "super",
        "switch", "this", "throw", "true", "try", "typeof", "var", "void", "while", "with",
        "implements", "interface", "let", "package", "private", "protected", "public", "static", "yield", "await",
    };

    /// <summary>The types TypeScript has built in, which no interface and no type alias can be called (TS2427, TS2457).</summary>
    private static readonly HashSet<string> BuiltInTypes = new(StringComparer.Ordinal)
    {
        "any", "unknown", "never", "number", "bigint", "boolean", "string", "symbol", "object", "undefined",
    };

    /// <summary>
    /// Words a type can be declared with, but not named by where a type stands
    /// (<c>Promise&lt;keyof&gt;</c> is TS1110): the type operators.
    /// </summary>
    private static readonly HashSet<string> TypeOperators = new(StringComparer.Ordinal) { "keyof", "readonly", "unique", "infer" };

    /// <summary>Names a binding of strict mode cannot have, a <c>const</c> among them.</summary>
    private static readonly HashSet<string> StrictBindings = new(StringComparer.Ordinal) { "arguments", "eval" };

    public static Declaration DeclarationOf(TypeDefinition type) => type switch
    {
        EnumType { WireFormat: IntegerEnumWireFormat } => Declaration.Const | Declaration.Alias,
        EnumType or UnionType or AliasType => Declaration.Alias,
        _ => Declaration.None,
    };

    /// <summary>
    /// Why a type that is declared as <paramref name="declaration"/> says cannot be called
    /// <paramref name="name"/> in TypeScript, as the rest of a sentence (<c>which is …</c>), or
    /// null when it can.
    /// </summary>
    public static string? WhyNotATypeName(string name, Declaration declaration)
    {
        if (ReservedWords.Contains(name))
            return "a word TypeScript reserves";
        if (BuiltInTypes.Contains(name))
            return "the name of a type TypeScript has built in";
        if (TypeOperators.Contains(name))
            return "a word TypeScript reads as a type operator where a type is named";
        if (declaration.HasFlag(Declaration.Const) && StrictBindings.Contains(name))
            return "a name strict mode gives no const";
        // `type as = …` does not parse; an interface can be called so.
        if (declaration.HasFlag(Declaration.Alias) && name == "as")
            return "a name TypeScript gives no type alias";
        return null;
    }
}
