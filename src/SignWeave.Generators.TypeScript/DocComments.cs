using System.Text;
using SignWeave.Core.IR;

namespace SignWeave.Generators.TypeScript;

/// <summary>
/// Renders JSDoc for generated TS declarations: the XML-doc summary and/or a
/// <c>@deprecated</c> tag from IR <see cref="Obsolescence"/>. When both are
/// present they merge into a single multi-line JSDoc block (never two blocks),
/// so IDEs show the summary and strike through deprecated members.
/// </summary>
internal static class DocComments
{
    public static void Append(StringBuilder sb, string? summary, Obsolescence? obsolete, string indent = "")
    {
        // A summary of several lines (the items of a list, #165) is a block of them.
        if (summary is not null && summary.Contains('\n'))
        {
            AppendLines(sb, summary, [], obsolete, indent);
            return;
        }

        var summaryText = string.IsNullOrWhiteSpace(summary) ? null : Sanitize(summary!);
        var deprecatedText = obsolete is null
            ? null
            : "@deprecated" + (string.IsNullOrWhiteSpace(obsolete.Message) ? "" : " " + Sanitize(obsolete.Message!));

        if (summaryText is null && deprecatedText is null)
            return;

        if (summaryText is not null && deprecatedText is not null)
        {
            sb.Append(indent).AppendLine("/**");
            sb.Append(indent).Append(" * ").AppendLine(summaryText);
            sb.Append(indent).Append(" * ").AppendLine(deprecatedText);
            sb.Append(indent).AppendLine(" */");
            return;
        }

        // Single-line form — matches the pre-existing summary-only emission.
        sb.Append(indent).Append("/** ").Append(summaryText ?? deprecatedText).AppendLine(" */");
    }

    /// <summary>
    /// A JSDoc block of a summary followed by lines of their own, e.g. the docs of a string
    /// union's members (#165), with a <c>@deprecated</c> tag last.
    /// </summary>
    public static void AppendLines(StringBuilder sb, string? summary, IEnumerable<string> lines, Obsolescence? obsolete, string indent = "")
    {
        sb.Append(indent).AppendLine("/**");
        foreach (var line in (summary ?? "").Split('\n').Where(l => !string.IsNullOrWhiteSpace(l)))
            sb.Append(indent).Append(" * ").AppendLine(Sanitize(line));
        foreach (var line in lines)
            sb.Append(indent).Append(" * ").AppendLine(Sanitize(line));
        if (obsolete is not null)
            sb.Append(indent).Append(" * @deprecated").AppendLine(string.IsNullOrWhiteSpace(obsolete.Message) ? "" : " " + Sanitize(obsolete.Message!));
        sb.Append(indent).AppendLine(" */");
    }

    /// <summary>Flattens newlines and defuses <c>*/</c> so the text cannot terminate the JSDoc block.</summary>
    private static string Sanitize(string s) => s.Replace("\n", " ").Replace("*/", "*\\/");
}
