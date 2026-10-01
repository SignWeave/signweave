using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;

namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// Reads XML doc comments from Roslyn symbols and reduces them to a single
/// plain-text summary. Complex tags (cref, param, returns) become plain text
/// in v1; richer rendering is deferred (see DESIGN.md §6.9).
/// </summary>
/// <remarks>
/// The same rules apply at every depth (#144), so a <c>&lt;see cref&gt;</c> inside
/// <c>&lt;b&gt;</c> or <c>&lt;para&gt;</c> keeps its content. References read as code-quoted names:
/// <c>&lt;see cref&gt;</c> without its documentation-ID prefix and namespace, <c>&lt;see langword&gt;</c>,
/// <c>&lt;paramref&gt;</c> and <c>&lt;typeparamref&gt;</c>. The result is plain text: emitters escape it
/// for their own comment syntax.
/// </remarks>
internal static class XmlDocReader
{
    private static readonly Regex Whitespace = new(@"\s+", RegexOptions.Compiled);
    private static readonly Regex GenericArity = new(@"`+\d+", RegexOptions.Compiled);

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

            var text = Whitespace.Replace(Flatten(summary), " ").Trim();
            return text.Length == 0 ? null : text;
        }
        catch
        {
            return null;
        }
    }

    private static string Flatten(XElement element) => string.Concat(element.Nodes().Select(Flatten));

    private static string Flatten(XNode node) => node switch
    {
        XText text => text.Value,
        XElement { Name.LocalName: "see" or "seealso" } see => Reference(see),
        XElement { Name.LocalName: "paramref" or "typeparamref" } reference => Code(reference.Attribute("name")?.Value),
        XElement { Name.LocalName: "para" or "br" } block => " " + Flatten(block) + " ",
        XElement other => Flatten(other),
        _ => string.Empty,
    };

    private static string Reference(XElement see)
    {
        if (see.Attribute("cref")?.Value is { Length: > 0 } cref)
            return Code(CrefName(cref));
        if (see.Attribute("langword")?.Value is { Length: > 0 } keyword)
            return Code(keyword);

        // <see href="…">text</see>: the text, else the address.
        var text = Flatten(see);
        return text.Trim().Length > 0 ? text : see.Attribute("href")?.Value ?? string.Empty;
    }

    private static string Code(string? name) => string.IsNullOrEmpty(name) ? string.Empty : "`" + name + "`";

    /// <summary>
    /// A documentation ID as a short name: <c>T:Ns.Outer.Type</c> → <c>Type</c>,
    /// <c>P:Ns.Type.Member</c> / <c>M:Ns.Type.Method(System.Int32)</c> → <c>Type.Member</c>, a
    /// constructor → <c>Type</c>. Namespaces stay out of the client's docs.
    /// </summary>
    private static string CrefName(string cref)
    {
        var kind = cref.Length > 2 && cref[1] == ':' ? cref[0] : '\0';
        var id = kind == '\0' ? cref : cref[2..];
        var parameters = id.IndexOf('(', StringComparison.Ordinal);
        if (parameters >= 0)
            id = id[..parameters];
        var parts = GenericArity.Replace(id, string.Empty).Split('.');

        if (kind is 'P' or 'F' or 'M' or 'E' && parts.Length >= 2)
            return parts[^1] == "#ctor" ? parts[^2] : $"{parts[^2]}.{parts[^1]}";
        return parts[^1];
    }
}
