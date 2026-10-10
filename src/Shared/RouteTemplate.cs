using System.Text;

namespace SignWeave.Routing;

/// <summary>
/// One part of a route template: literal text, or a <c>{placeholder}</c>. <see cref="Text"/> is
/// the part as written in the template.
/// </summary>
internal sealed record RoutePart(string Text, string? ParameterName = null, bool IsCatchAll = false, bool IsOptional = false, bool HasDefault = false);

/// <summary>
/// Reads the placeholders of an ASP.NET Core route template (#153): <c>{name}</c>, constraints
/// (<c>{id:int:min(1)}</c>), optional (<c>{id?}</c>), default-valued (<c>{page=1}</c>) and
/// catch-all (<c>{*path}</c>, <c>{**path}</c>). The extractor and the REST emitters share it, so
/// they agree on what a placeholder is.
/// </summary>
internal static class RouteTemplate
{
    public static IReadOnlyList<RoutePart> Parse(string template)
    {
        var parts = new List<RoutePart>();
        var literal = new StringBuilder();
        var i = 0;
        while (i < template.Length)
        {
            // "{{" and "}}" are literal braces.
            if (IsDoubled(template, i))
            {
                literal.Append(template, i, 2);
                i += 2;
                continue;
            }

            var end = template[i] == '{' ? PlaceholderEnd(template, i + 1) : -1;
            if (end < 0)
            {
                literal.Append(template[i]);
                i++;
                continue;
            }

            if (literal.Length > 0)
            {
                parts.Add(new RoutePart(literal.ToString()));
                literal.Clear();
            }
            parts.Add(Placeholder(template[i..(end + 1)]));
            i = end + 1;
        }

        if (literal.Length > 0)
            parts.Add(new RoutePart(literal.ToString()));
        return parts;
    }

    /// <summary>
    /// Compares a placeholder's name to a parameter's the way ASP.NET Core matches route values:
    /// without regard to case.
    /// </summary>
    public static bool Names(RoutePart part, string parameterName)
        => string.Equals(part.ParameterName, parameterName, StringComparison.OrdinalIgnoreCase);

    private static bool IsDoubled(string template, int index)
        => template[index] is '{' or '}' && index + 1 < template.Length && template[index + 1] == template[index];

    /// <summary>The index of the placeholder's closing brace, or -1. A regex constraint may contain doubled braces.</summary>
    private static int PlaceholderEnd(string template, int from)
    {
        for (var i = from; i < template.Length; i++)
        {
            if (IsDoubled(template, i))
                i++;
            else if (template[i] == '}')
                return i;
        }
        return -1;
    }

    private static RoutePart Placeholder(string text)
    {
        var inner = text.AsSpan(1, text.Length - 2);
        var isCatchAll = inner.StartsWith("*");
        inner = inner.TrimStart('*');

        // The name ends at the first constraint (":"), default ("=") or optional marker ("?").
        var nameEnd = inner.IndexOfAny(':', '=', '?');
        var name = nameEnd < 0 ? inner : inner[..nameEnd];
        var rest = nameEnd < 0 ? ReadOnlySpan<char>.Empty : inner[nameEnd..];

        return new RoutePart(
            text,
            name.ToString(),
            isCatchAll,
            IsOptional: rest.EndsWith("?"),
            HasDefault: HasDefaultValue(rest));
    }

    /// <summary>An "=" outside a constraint's arguments starts the default value.</summary>
    private static bool HasDefaultValue(ReadOnlySpan<char> afterName)
    {
        var depth = 0;
        foreach (var c in afterName)
        {
            if (c == '(')
                depth++;
            else if (c == ')')
                depth--;
            else if (c == '=' && depth == 0)
                return true;
        }
        return false;
    }
}
