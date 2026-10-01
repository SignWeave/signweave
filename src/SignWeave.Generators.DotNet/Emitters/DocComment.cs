using System.Text;

namespace SignWeave.Generators.DotNet.Emitters;

/// <summary>
/// Writes an IR summary as a <c>/// &lt;summary&gt;</c> line. The IR holds plain text, so <c>&amp;</c>,
/// <c>&lt;</c> and <c>&gt;</c> are escaped; unescaped, each is a CS1570 and cuts the summary short (#144).
/// </summary>
internal static class DocComment
{
    public static void Append(StringBuilder sb, string? doc, string indent)
    {
        if (string.IsNullOrWhiteSpace(doc))
            return;
        sb.Append(indent).Append("/// <summary>").Append(Escape(doc.Replace("\n", " "))).AppendLine("</summary>");
    }

    private static string Escape(string text) => text
        .Replace("&", "&amp;")
        .Replace("<", "&lt;")
        .Replace(">", "&gt;");
}
