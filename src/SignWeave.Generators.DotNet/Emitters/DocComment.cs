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
        if (!doc.Contains('\n'))
        {
            sb.Append(indent).Append("/// <summary>").Append(Escape(doc)).AppendLine("</summary>");
            return;
        }

        // A summary of several lines has the items of a list, "- …" each (#165): they are an XML
        // list again, which IntelliSense shows as one.
        sb.Append(indent).AppendLine("/// <summary>");
        var inList = false;
        foreach (var line in doc.Split('\n'))
        {
            var item = line.StartsWith("- ", StringComparison.Ordinal);
            if (item && !inList)
                sb.Append(indent).AppendLine("/// <list type=\"bullet\">");
            if (!item && inList)
                sb.Append(indent).AppendLine("/// </list>");
            inList = item;
            sb.Append(indent).Append("/// ")
                .Append(item ? "<item><description>" + Escape(line[2..]) + "</description></item>" : Escape(line))
                .AppendLine();
        }
        if (inList)
            sb.Append(indent).AppendLine("/// </list>");
        sb.Append(indent).AppendLine("/// </summary>");
    }

    /// <summary>
    /// Inserts a <c>/// &lt;param&gt;</c> line at <paramref name="at"/> for each parameter, when one
    /// of them has a summary (#165): the compiler gives a positional record's property the doc of
    /// its parameter. Every parameter gets one then, an empty one where it has none, since a
    /// <c>&lt;param&gt;</c> for some and not others is CS1573 in the generated project, which writes
    /// a documentation file.
    /// </summary>
    public static void InsertParameters(StringBuilder sb, int at, IReadOnlyList<(string Name, string? Doc)> parameters, string indent)
    {
        if (parameters.All(p => string.IsNullOrWhiteSpace(p.Doc)))
            return;
        var lines = new StringBuilder();
        foreach (var (name, doc) in parameters)
        {
            // A <param> names the parameter without the @ of a keyword.
            lines.Append(indent).Append("/// <param name=\"").Append(name.TrimStart('@')).Append("\">")
                .Append(string.IsNullOrWhiteSpace(doc) ? "" : Escape(doc.Replace("\n", " ")))
                .Append("</param>").Append('\n');
        }
        sb.Insert(at, lines.ToString());
    }

    private static string Escape(string text) => text
        .Replace("&", "&amp;")
        .Replace("<", "&lt;")
        .Replace(">", "&gt;");
}
