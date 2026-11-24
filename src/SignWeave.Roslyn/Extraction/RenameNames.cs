using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis.CSharp;
using SignWeave.Config;

namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// Whether the name a <c>[ClientRename]</c> gives can be a name in the generated client (#56).
/// The attribute takes any string; a name with a <c>-</c> or a space, or a keyword, would give a
/// client that does not compile.
/// </summary>
internal static partial class RenameNames
{
    private static readonly HashSet<string> TypeScriptReservedWords = new(StringComparer.Ordinal)
    {
        "break", "case", "catch", "class", "const", "continue", "debugger", "default", "delete", "do", "else", "enum", "export",
        "extends", "false", "finally", "for", "function", "if", "import", "in", "instanceof", "new", "null", "return", "super",
        "switch", "this", "throw", "true", "try", "typeof", "var", "void", "while", "with",
        "implements", "interface", "let", "package", "private", "protected", "public", "static", "yield", "await",
    };

    /// <summary>
    /// Why <paramref name="name"/> cannot be a name for a target of <paramref name="adapter"/>,
    /// as the rest of a sentence about it, or null when it can. A target outside the known
    /// adapters may feed any of them and gets every rule.
    /// </summary>
    public static string? WhyNot(string name, string adapter)
    {
        if (!Identifier().IsMatch(name))
            return "is no identifier (a letter or '_', then letters, digits and '_')";

        var typeScript = adapter is Adapters.TypeScript or Adapters.Vue or Adapters.React;
        var dotNet = adapter == Adapters.DotNet;
        if (!typeScript && SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None)
            return "is a keyword of C#";
        // TypeScript lowers the first letter of a method name.
        if (!dotNet && (TypeScriptReservedWords.Contains(name) || TypeScriptReservedWords.Contains(char.ToLowerInvariant(name[0]) + name[1..])))
            return "is a keyword of TypeScript";

        return null;
    }

    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]*$")]
    private static partial Regex Identifier();
}
