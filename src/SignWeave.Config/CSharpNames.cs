using Microsoft.CodeAnalysis.CSharp;

namespace SignWeave.Config;

/// <summary>
/// Validates user-supplied names that end up verbatim in generated C#. Reserved keywords
/// are rejected; contextual keywords (<c>record</c>, <c>var</c>, …) are legal identifiers.
/// </summary>
public static class CSharpNames
{
    /// <summary>A dot-separated sequence of identifiers, e.g. <c>MyApp.Client</c>.</summary>
    public static bool IsValidNamespace(string value)
        => !string.IsNullOrEmpty(value) && value.Split('.').All(IsValidIdentifier);

    /// <summary>A single identifier without dots, e.g. <c>MyApp</c>.</summary>
    public static bool IsValidIdentifier(string value)
        => SyntaxFacts.IsValidIdentifier(value)
           && SyntaxFacts.GetKeywordKind(value) == SyntaxKind.None;
}
