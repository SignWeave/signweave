using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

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
/// <param name="Constraints">
/// The placeholder's inline constraints as written, e.g. <c>int</c>, <c>range(1,9)</c>,
/// <c>regex(^\d+$)</c>; null for none. <see cref="RouteConstraints"/> tells what passes them.
/// </param>
internal sealed record RoutePart(
    string Text, string? ParameterName = null, bool IsCatchAll = false, bool IsOptional = false, bool HasDefault = false,
    IReadOnlyList<string>? Constraints = null);

/// <summary>How a value that has a name and a number, an enum, has to be written to match a route.</summary>
internal enum RouteValueForm
{
    /// <summary>The constraints do not decide it: both forms pass, or it cannot be told.</summary>
    Either,

    /// <summary>Only the numbers pass the constraints.</summary>
    Number,

    /// <summary>Only the names pass the constraints.</summary>
    Name,
}

/// <summary>
/// Tells which text of an enum passes a placeholder's inline constraints (#163, ADR 0029): the
/// member's number or its name. <c>{status:int}</c> does not match <c>Open</c>, and
/// <c>{status:alpha}</c> does not match <c>1</c>.
/// </summary>
/// <remarks>
/// The constraints are those of ASP.NET Core's default constraint map, evaluated here as the
/// framework evaluates them, for the numbers and the names of the enum at hand. A constraint the
/// application registers itself is not known and counts as passed.
/// </remarks>
internal static class RouteConstraints
{
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(1);

    /// <summary>
    /// The form every member of the enum has to be written in to pass the constraints of
    /// <paramref name="part"/>: <see cref="RouteValueForm.Number"/> when every number passes and
    /// some name does not, <see cref="RouteValueForm.Name"/> when every name passes and some
    /// number does not, else <see cref="RouteValueForm.Either"/>.
    /// </summary>
    public static RouteValueForm EnumForm(RoutePart part, IReadOnlyCollection<(string Name, Int128 Number)> members)
    {
        if (part.Constraints is not { Count: > 0 } constraints || members.Count == 0)
            return RouteValueForm.Either;

        bool Passes(string text) => constraints.All(constraint => RouteConstraints.Passes(constraint, text) ?? true);
        var numbers = members.All(m => Passes(m.Number.ToString(CultureInfo.InvariantCulture)));
        var names = members.All(m => Passes(m.Name));
        return numbers && !names ? RouteValueForm.Number
            : names && !numbers ? RouteValueForm.Name
            : RouteValueForm.Either;
    }

    /// <summary>Whether <paramref name="text"/> passes the constraint; null when the constraint is not known.</summary>
    private static bool? Passes(string constraint, string text)
    {
        var open = constraint.IndexOf('(');
        var name = (open < 0 ? constraint : constraint[..open]).ToLowerInvariant();
        var argument = open < 0 || !constraint.EndsWith(')') ? string.Empty : constraint[(open + 1)..^1];
        var arguments = argument.Split(',').Select(a => a.Trim()).ToArray();
        var invariant = CultureInfo.InvariantCulture;

        long? Argument(int index) => index < arguments.Length && long.TryParse(arguments[index], NumberStyles.Integer, invariant, out var value) ? value : null;
        long? number = long.TryParse(text, NumberStyles.Integer, invariant, out var parsed) ? parsed : null;

        switch (name)
        {
            case "int":
                return int.TryParse(text, NumberStyles.Integer, invariant, out _);
            case "long":
                return number is not null;
            case "decimal":
                return decimal.TryParse(text, NumberStyles.Number, invariant, out _);
            case "double" or "float":
                return double.TryParse(text, NumberStyles.Float | NumberStyles.AllowThousands, invariant, out _);
            case "bool":
                return bool.TryParse(text, out _);
            case "guid":
                return Guid.TryParse(text, out _);
            case "datetime":
                return DateTime.TryParse(text, invariant, DateTimeStyles.None, out _);
            case "min":
                return Argument(0) is { } min ? number >= min : null;
            case "max":
                return Argument(0) is { } max ? number <= max : null;
            case "range":
                return Argument(0) is { } from && Argument(1) is { } to ? number >= from && number <= to : null;
            case "alpha":
                return text.All(c => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z');
            case "minlength":
                return Argument(0) is { } least ? text.Length >= least : null;
            case "maxlength":
                return Argument(0) is { } most ? text.Length <= most : null;
            case "length":
                return arguments.Length == 1
                    ? Argument(0) is { } exact ? text.Length == exact : null
                    : Argument(0) is { } shortest && Argument(1) is { } longest ? text.Length >= shortest && text.Length <= longest : null;
            case "required":
                return text.Length > 0;
            case "regex":
                try
                {
                    // In a template a brace and a bracket of the pattern are doubled. The
                    // framework matches without regard to case.
                    var pattern = argument.Replace("{{", "{").Replace("}}", "}").Replace("[[", "[").Replace("]]", "]");
                    return Regex.IsMatch(text, pattern, RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, RegexTimeout);
                }
                catch (Exception e) when (e is ArgumentException or RegexMatchTimeoutException)
                {
                    return null;
                }
            default:
                return null;
        }
    }
}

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
/// The route matches without this placeholder, and the caller may pass no value. That is so in
/// two places (#177):
/// <list type="bullet">
///   <item>a placeholder that is a whole segment, when nothing that is always sent comes after
///   it: ASP.NET Core matches an optional or default-valued segment that is missing only at
///   the end of the path;</item>
///   <item>an optional placeholder behind a dot that ends its segment (<c>{name}.{ext?}</c>),
///   wherever the segment stands: the framework matches the segment without the dot and it.</item>
/// </list>
/// Any other placeholder that shares its segment is needed, a default-valued one too.
/// </param>
/// <param name="Later">
/// The placeholders after this one that it can only be left out together with: a value for a
/// later segment needs a value here. Empty for a placeholder behind a dot.
/// </param>
/// <param name="Separator">
/// For a placeholder that can be left out, the text before it that is left out with it: "/"
/// for a segment, "." for a placeholder behind a dot. ASP.NET Core does not match
/// <c>files/report.</c> for <c>files/{name}.{ext?}</c>.
/// </param>
/// <param name="IsLeftOutAlways">
/// No parameter fills the placeholder, and the route matches without it: it is never sent, and
/// neither is its <paramref name="Separator"/>. A placeholder without a parameter that the route
/// needs has no slot and is sent as written.
/// </param>
internal sealed record RouteSlot(
    RoutePart Part, bool CanBeDotSegment, bool StartsPath, bool CanBeLeftOut, IReadOnlyList<RoutePart> Later, string Separator = "/",
    bool IsLeftOutAlways = false);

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
    /// The slot of every part of a parsed template, in the same order; null for a part that is
    /// sent as written: literal text, and a placeholder without a parameter that the route needs.
    /// </summary>
    /// <param name="parts">The parsed template.</param>
    /// <param name="takesValue">
    /// Whether a placeholder is filled by a path parameter. One that is not is never sent where
    /// the route matches without it (<see cref="RouteSlot.IsLeftOutAlways"/>), and stays as
    /// written where it does not.
    /// </param>
    /// <param name="mayHaveNoValue">
    /// Whether the caller may pass no value for a placeholder that takes one: its kind is
    /// optional, default-valued or catch-all, and its parameter admits null.
    /// </param>
    public static IReadOnlyList<RouteSlot?> Slots(IReadOnlyList<RoutePart> parts, Func<RoutePart, bool> takesValue, Func<RoutePart, bool> mayHaveNoValue)
    {
        bool IsSlot(RoutePart part) => part.ParameterName is not null && takesValue(part);
        bool IsWholeSegment(int i) => RestOfSegment(parts, i) is { Length: 0 };

        // The placeholders nothing fills that the route matches without (#177): an optional one
        // behind a dot, and a segment at the end of the path with nothing behind it that is, or
        // may be, sent. Decided from the end, since it depends on what follows.
        var dropped = new bool[parts.Count];
        for (var i = parts.Count - 1; i >= 0; i--)
        {
            var part = parts[i];
            if (part.ParameterName is null || takesValue(part))
                continue;

            dropped[i] = IsOptionalBehindDot(parts, i)
                || ((part.IsOptional || part.HasDefault || part.IsCatchAll)
                    && IsWholeSegment(i)
                    && Enumerable.Range(i + 1, parts.Count - i - 1).All(j => dropped[j] || IsSeparatorOfDropped(j)));
        }

        // The "/" between segments, and the "." before a placeholder that is dropped with it.
        bool IsSeparatorOfDropped(int j) => parts[j].ParameterName is null
            && (parts[j].Text.All(c => c == '/') || (parts[j].Text == "." && j + 1 < parts.Count && dropped[j + 1]));

        // An optional placeholder behind a dot that is left out without a value (#177): the
        // caller may pass none, or it never has one.
        bool IsLeftOutBehindDot(int i) => IsOptionalBehindDot(parts, i) && (dropped[i] || (IsSlot(parts[i]) && mayHaveNoValue(parts[i])));
        bool IsAlwaysSent(int i)
        {
            if (dropped[i])
                return false;
            if (IsSlot(parts[i]))
                return !(IsLeftOutBehindDot(i) || (IsWholeSegment(i) && mayHaveNoValue(parts[i])));
            // Text, and a placeholder that is sent as written. The dot before a placeholder
            // that is left out goes with it.
            return parts[i].Text.Any(c => c != '/') && !(parts[i].Text == "." && i + 1 < parts.Count && IsLeftOutBehindDot(i + 1));
        }

        var slots = new RouteSlot?[parts.Count];
        for (var i = 0; i < parts.Count; i++)
        {
            if (dropped[i])
            {
                slots[i] = new RouteSlot(
                    parts[i], CanBeDotSegment: false, StartsPath: false, CanBeLeftOut: true, Later: [],
                    Separator: IsOptionalBehindDot(parts, i) ? "." : "/", IsLeftOutAlways: true);
                continue;
            }

            if (!IsSlot(parts[i]))
                continue;

            var behindDot = IsLeftOutBehindDot(i);
            var later = Enumerable.Range(i + 1, parts.Count - i - 1);
            var canBeLeftOut = behindDot || (IsWholeSegment(i) && mayHaveNoValue(parts[i]) && !later.Any(IsAlwaysSent));
            // Without the placeholder behind its dot, this one is its segment alone.
            var alone = i + 2 < parts.Count && parts[i + 1].Text == "." && IsLeftOutBehindDot(i + 2)
                ? RestOfSegment(parts.Take(i + 1).ToList(), i)
                : RestOfSegment(parts, i);
            slots[i] = new RouteSlot(
                parts[i],
                CanBeDotSegment: alone is not null && alone.All(c => c == '.'),
                StartsPath: parts.Take(i).All(part => part.ParameterName is null && part.Text.All(c => c == '/')),
                canBeLeftOut,
                Later: canBeLeftOut && !behindDot ? later.Where(j => IsSlot(parts[j]) && !IsLeftOutBehindDot(j)).Select(j => parts[j]).ToList() : [],
                Separator: behindDot ? "." : "/");
        }
        return slots;
    }

    /// <summary>
    /// Whether the placeholder at <paramref name="index"/> is optional, ends its segment and
    /// stands behind a dot that follows another placeholder: <c>{name}.{ext?}</c>. That is the
    /// one place where ASP.NET Core accepts an optional placeholder that shares its segment.
    /// </summary>
    private static bool IsOptionalBehindDot(IReadOnlyList<RoutePart> parts, int index)
        => parts[index].IsOptional
            && index >= 2
            && parts[index - 1] is { ParameterName: null, Text: "." }
            && parts[index - 2].ParameterName is not null
            && (index + 1 == parts.Count || (parts[index + 1].ParameterName is null && parts[index + 1].Text.StartsWith('/')));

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
            Constraints: Constraints(rest));
    }

    /// <summary>
    /// The constraints after the name, as written; null for none. One starts at a ":" outside of
    /// another constraint's arguments; the default value and the optional marker end them.
    /// </summary>
    private static List<string>? Constraints(ReadOnlySpan<char> afterName)
    {
        List<string>? constraints = null;
        var depth = 0;
        var start = -1;
        for (var i = 0; i <= afterName.Length; i++)
        {
            var c = i < afterName.Length ? afterName[i] : '\0';
            if (c == '(')
                depth++;
            else if (c == ')')
                depth--;

            var ends = i == afterName.Length || (depth == 0 && (c is ':' or '=' || (c == '?' && i == afterName.Length - 1)));
            if (!ends)
                continue;

            if (start >= 0 && i > start)
                (constraints ??= []).Add(afterName[start..i].ToString());
            if (c != ':')
                break;
            start = i + 1;
        }
        return constraints;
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
