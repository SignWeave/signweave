using System.Xml.Linq;
using Microsoft.CodeAnalysis;

namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// Reads XML doc comments from Roslyn symbols and reduces them to a single
/// plain-text summary. Complex tags (cref, param, returns) become plain text
/// in v1; richer rendering is deferred (see DESIGN.md §6.9).
/// </summary>
internal static class XmlDocReader
{
    public static string? GetSummary(ISymbol symbol)
    {
        var xml = symbol.GetDocumentationCommentXml();
        if (string.IsNullOrWhiteSpace(xml))
            return null;

        try
        {
            var doc = XDocument.Parse(xml);
            var summary = doc.Root?.Element("summary");
            if (summary is null)
                return null;

            // Read all text content, normalising whitespace.
            var raw = string.Concat(summary.Nodes()
                .Select(n => n switch
                {
                    XText text => text.Value,
                    XElement element when element.Name.LocalName == "see"
                        => "`" + (element.Attribute("cref")?.Value ?? string.Empty) + "`",
                    XElement element => element.Value,
                    _ => string.Empty,
                }));

            var trimmed = string.Join(" ", raw.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(line => line.Trim()))
                .Trim();

            return string.IsNullOrEmpty(trimmed) ? null : trimmed;
        }
        catch
        {
            return null;
        }
    }
}
