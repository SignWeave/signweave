using System.Text;

namespace SignWeave.Routing;

/// <summary>
/// One part of a route template: literal text, or a <c>{placeholder}</c>. <see cref="Text"/> is
/// the part as written in the template.
/// </summary>
/// <param name="Text">The part as written.</param>
/// <param name="ParameterName">The placeholder's name; null for literal text.</param>
/// <param name="IsCatchAll">The placeholder takes the rest of the path.</param>
/// <param name="IsOptional">The placeholder ends with "?".</param>
/// <param name="HasDefault">The placeholder has a default value.</param>
/// <param name="NeedsNumber">
/// The placeholder has a constraint that only a number satisfies (<c>int</c>, <c>long</c>,
/// <c>decimal</c>, <c>double</c>, <c>float</c>, <c>min</c>, <c>max</c>, <c>range</c>). A value
/// that has a name and a number, an enum, has to be sent as its number to match the route.
/// </param>
internal sealed record RoutePart(
    string Text, string? ParameterName = null, bool IsCatchAll = false, bool IsOptional = false, bool HasDefault = false, bool NeedsNumber = false);

/// <summary>
/// Where a placeholder that takes a path value stands in the path, which decides what its value
/// may be (ADR 0030). The REST emitters share it, so every client refuses the same values.
/// </summary>
/// <param name="Part">The placeholder.</param>
/// <param name="CanBeDotSegment">
/// The value can be a whole path segment "." or "..": the placeholder is alone in its segment,
/// or with dots only.
/// </param>
/// <param name="StartsPath">Nothing but "/" stands before the placeholder.</param>
/// <param name="CanBeLeftOut">
/// The route matches without this segment: the caller may pass no value, and nothing that is
/// always sent comes after it. ASP.NET Core matches an optional or default-valued segment that
/// is missing only at the end of the path.
/// </param>
/// <param name="Later">
/// The placeholders after this one, when it can be left out. All of them can be left out too,
/// and this one only together with them: a value for a later one needs a value here.
/// </param>
internal sealed record RouteSlot(RoutePart Part, bool CanBeDotSegment, bool StartsPath, bool CanBeLeftOut, IReadOnlyList<RoutePart> Later);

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
    /// The slot of every part of a parsed template, in the same order; null for a part that takes
    /// no path value.
    /// </summary>
    /// <param name="parts">The parsed template.</param>
    /// <param name="takesValue">Whether a placeholder is filled by a path parameter. One that is not stays as written.</param>
    /// <param name="mayHaveNoValue">
    /// Whether the caller may pass no value for a placeholder: its kind is optional, default-valued
    /// or catch-all, and its parameter admits null.
    /// </param>
    public static IReadOnlyList<RouteSlot?> Slots(IReadOnlyList<RoutePart> parts, Func<RoutePart, bool> takesValue, Func<RoutePart, bool> mayHaveNoValue)
    {
        bool IsSlot(RoutePart part) => part.ParameterName is not null && takesValue(part);
        bool IsAlwaysSent(RoutePart part) => IsSlot(part) ? !mayHaveNoValue(part) : part.Text.Any(c => c != '/');

        var slots = new RouteSlot?[parts.Count];
        for (var i = 0; i < parts.Count; i++)
        {
            if (!IsSlot(parts[i]))
                continue;

            var canBeLeftOut = mayHaveNoValue(parts[i]) && !parts.Skip(i + 1).Any(IsAlwaysSent);
            slots[i] = new RouteSlot(
                parts[i],
                CanBeDotSegment: RestOfSegment(parts, i) is { } rest && rest.All(c => c == '.'),
                StartsPath: parts.Take(i).All(part => part.ParameterName is null && part.Text.All(c => c == '/')),
                canBeLeftOut,
                Later: canBeLeftOut ? parts.Skip(i + 1).Where(IsSlot).ToList() : []);
        }
        return slots;
    }

    /// <summary>
    /// The text that shares a path segment with the placeholder at <paramref name="index"/>, or
    /// null when another placeholder is in the segment as well.
    /// </summary>
    private static string? RestOfSegment(IReadOnlyList<RoutePart> parts, int index)
    {
        var before = string.Empty;
        if (index > 0)
        {
            if (parts[index - 1].ParameterName is not null)
                return null;
            before = parts[index - 1].Text;
            before = before[(before.LastIndexOf('/') + 1)..];
            // Without a "/" the literal belongs to the segment whole, and so does what is before it.
            if (before.Length == parts[index - 1].Text.Length && index > 1)
                return null;
        }

        var after = string.Empty;
        if (index + 1 < parts.Count)
        {
            if (parts[index + 1].ParameterName is not null)
                return null;
            after = parts[index + 1].Text;
            var slash = after.IndexOf('/');
            if (slash < 0 && index + 2 < parts.Count)
                return null;
            after = slash < 0 ? after : after[..slash];
        }

        return before + after;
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
            HasDefault: HasDefaultValue(rest),
            NeedsNumber: HasNumericConstraint(rest));
    }

    /// <summary>
    /// The inline constraints of ASP.NET Core's default constraint map that a number satisfies
    /// and other text does not. A constraint the application registers itself is not known here.
    /// </summary>
    private static readonly string[] NumericConstraints = ["int", "long", "decimal", "double", "float", "min", "max", "range"];

    /// <summary>
    /// Whether one of the constraints after the name is numeric. A constraint starts at a ":"
    /// outside of another constraint's arguments, and the default value ends them.
    /// </summary>
    private static bool HasNumericConstraint(ReadOnlySpan<char> afterName)
    {
        var depth = 0;
        var start = -1;
        for (var i = 0; i <= afterName.Length; i++)
        {
            var c = i < afterName.Length ? afterName[i] : '\0';
            if (c == '(')
                depth++;
            else if (c == ')')
                depth--;

            // The name of a constraint ends at its arguments, at the next constraint, at the
            // default value, at the optional marker and at the end.
            var ends = i == afterName.Length || c == '(' && depth == 1 || depth == 0 && c is ':' or '=' or '?';
            if (ends && start >= 0)
            {
                var name = afterName[start..i];
                foreach (var numeric in NumericConstraints)
                {
                    if (name.Equals(numeric, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
                start = -1;
            }

            if (depth == 0 && c == '=')
                return false;
            if (depth == 0 && c == ':')
                start = i + 1;
        }
        return false;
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
