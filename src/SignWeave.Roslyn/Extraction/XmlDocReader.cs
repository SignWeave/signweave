using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;

namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// Reads XML doc comments from Roslyn symbols and reduces them to a single
/// plain-text summary, and the <c>&lt;param&gt;</c> of a parameter the same way (ADR 0044).
/// Complex tags (cref, returns) become plain text in v1; richer rendering is deferred (see DESIGN.md §6.9).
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

    public static string? GetSummary(ISymbol symbol) => Summary(symbol, depth: 0);

    private static string? Summary(ISymbol symbol, int depth)
    {
        var root = Parse(symbol.GetDocumentationCommentXml());
        if (root?.Element("summary") is { } summary)
            return Text(summary);

        // <inheritdoc/> without a cref: the doc of the member it overrides or implements, or of
        // the base type (#165). A cref names a symbol the reader has no compilation to look up.
        if (root?.Element("inheritdoc") is { } inheritdoc && inheritdoc.Attribute("cref") is null && depth < 8)
        {
            foreach (var inherited in InheritsFrom(symbol))
            {
                if (Summary(inherited, depth + 1) is { } text)
                    return text;
            }
        }
        return null;
    }

    /// <summary>
    /// What the method's <c>&lt;param&gt;</c> says about the parameter. <c>&lt;inheritdoc/&gt;</c> is
    /// followed as for the summary; the parameter is then found by its place, since a method
    /// that overrides or implements another may name it differently.
    /// </summary>
    public static string? GetParameter(IParameterSymbol parameter)
        => parameter.ContainingSymbol is IMethodSymbol method ? Parameter(method, parameter.Ordinal, depth: 0) : null;

    private static string? Parameter(IMethodSymbol method, int ordinal, int depth)
    {
        if (ordinal >= method.Parameters.Length)
            return null;
        var root = Parse(method.GetDocumentationCommentXml());
        if (root?.Elements("param").FirstOrDefault(p => p.Attribute("name")?.Value == method.Parameters[ordinal].Name) is { } param)
            return Text(param);
        if (root?.Element("inheritdoc") is not { } inheritdoc || inheritdoc.Attribute("cref") is not null || depth >= 8)
            return null;
        return InheritsFrom(method).OfType<IMethodSymbol>()
            .Select(inherited => Parameter(inherited, ordinal, depth + 1))
            .FirstOrDefault(text => text is not null);
    }

    private static XElement? Parse(string? xml)
    {
        if (string.IsNullOrWhiteSpace(xml))
            return null;
        try
        {
            // Whitespace that stands alone between two elements is a word break (#187):
            // without PreserveWhitespace the reader drops it, and "<c>404</c> <c>Not found</c>"
            // read "404Not found". Text() collapses every run of whitespace to one space.
            return XDocument.Parse(xml, LoadOptions.PreserveWhitespace).Root;
        }
        catch (System.Xml.XmlException)
        {
            return null;
        }
    }

    private static string? Text(XElement element)
    {
        // The breaks of a list stay, as "\n"; whitespace around them goes.
        var lines = Flatten(element).Split(LineBreak)
            .Select(line => Whitespace.Replace(line, " ").Trim())
            .Where(line => line.Length > 0);
        var text = string.Join("\n", lines);
        return text.Length == 0 ? null : text;
    }

    /// <summary>What an <c>&lt;inheritdoc/&gt;</c> without a cref takes the doc of, nearest first.</summary>
    private static IEnumerable<ISymbol> InheritsFrom(ISymbol symbol)
    {
        switch (symbol)
        {
            case INamedTypeSymbol type:
                if (type.BaseType is { SpecialType: not SpecialType.System_Object and not SpecialType.System_ValueType } baseType)
                    yield return baseType;
                foreach (var implemented in type.Interfaces)
                    yield return implemented;
                yield break;
            case IPropertySymbol { OverriddenProperty: { } overridden }:
                yield return overridden;
                break;
            case IMethodSymbol { OverriddenMethod: { } overridden }:
                yield return overridden;
                break;
        }

        if (symbol.ContainingType is { } owner)
        {
            foreach (var member in owner.AllInterfaces.SelectMany(i => i.GetMembers(symbol.Name)))
            {
                if (SymbolEqualityComparer.Default.Equals(owner.FindImplementationForInterfaceMember(member), symbol))
                    yield return member;
            }
        }
    }

    private static string Flatten(XElement element) => string.Concat(element.Nodes().Select(Flatten));

    private static string Flatten(XNode node) => node switch
    {
        XText text => text.Value,
        XElement { Name.LocalName: "see" or "seealso" } see => Reference(see),
        XElement { Name.LocalName: "paramref" or "typeparamref" } reference => Code(reference.Attribute("name")?.Value),
        XElement { Name.LocalName: "para" or "br" } block => " " + Flatten(block) + " ",
        // Each item of a list is a line of its own (#165), "term: description" for both.
        XElement { Name.LocalName: "list" } list => string.Concat(list.Elements("item").Select(Item)) + LineBreak,
        XElement other => Flatten(other),
        _ => string.Empty,
    };

    /// <summary>Where the plain text breaks a line; any other run of whitespace is one space.</summary>
    private const char LineBreak = (char)0x2028;

    private static string Item(XElement item)
    {
        var term = item.Element("term") is { } t ? Flatten(t).Trim() : "";
        var description = item.Element("description") is { } d ? Flatten(d).Trim() : Flatten(item).Trim();
        return LineBreak + "- " + (term.Length > 0 && item.Element("description") is not null ? $"{term}: {description}" : description);
    }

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
