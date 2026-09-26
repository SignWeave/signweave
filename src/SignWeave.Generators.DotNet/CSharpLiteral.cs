namespace SignWeave.Generators.DotNet;

internal static class CSharpLiteral
{
    /// <summary>Renders <paramref name="value"/> as a quoted, escaped C# string literal.</summary>
    public static string String(string value) => "\"" + value
        .Replace("\\", "\\\\")
        .Replace("\"", "\\\"")
        .Replace("\r", "\\r")
        .Replace("\n", "\\n")
        .Replace("\t", "\\t") + "\"";
}
