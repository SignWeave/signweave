namespace SignWeave.Config;

/// <summary>
/// Simple glob pattern matching for fully-qualified type names.
/// Supports <c>*</c> (one part of the name between dots, or the rest of a part) and <c>**</c>
/// (any number of parts, none included). A <c>**</c> between dots, or at an end of the pattern
/// next to one, is whole parts: <c>Foo.Bar.**</c> matches <c>Foo.Bar</c> and
/// <c>Foo.Bar.Baz</c>, and not <c>Foo.Barista</c> (#476). Next to other text it is any text:
/// <c>**Controller</c>.
/// </summary>
public static class GlobMatcher
{
    public static bool Matches(string pattern, string value)
    {
        if (pattern is null)
            throw new ArgumentNullException(nameof(pattern));
        if (value is null)
            throw new ArgumentNullException(nameof(value));

        return MatchFrom(pattern, 0, value, 0);
    }

    private static bool MatchFrom(string pattern, int pi, string value, int vi)
    {
        while (pi < pattern.Length)
        {
            // ".**" that is whole parts: what is matched so far ends a part of the name, and any
            // number of parts follow, none included ("Foo.**" matches "Foo" and "Foo.Bar").
            if (pattern[pi] == '.' && IsWholeParts(pattern, pi + 1))
            {
                if (vi < value.Length && value[vi] != '.')
                    return false;

                var rest = pi + 3;
                if (rest == pattern.Length)
                    return true;

                for (var end = vi; end <= value.Length; end++)
                {
                    if ((end == value.Length || value[end] == '.') && MatchFrom(pattern, rest, value, end))
                        return true;
                }
                return false;
            }

            // "**" that is whole parts at the start of the pattern: the rest begins at a part.
            if (IsWholeParts(pattern, pi))
            {
                if (pi + 2 == pattern.Length)
                    return true;

                for (var start = vi; start <= value.Length; start++)
                {
                    if ((start == vi || value[start - 1] == '.') && MatchFrom(pattern, pi + 3, value, start))
                        return true;
                }
                return false;
            }

            // "**" next to other text ("**Controller"): any text, over dots as well.
            if (IsDoubleStar(pattern, pi))
            {
                for (var advance = vi; advance <= value.Length; advance++)
                {
                    if (MatchFrom(pattern, pi + 2, value, advance))
                        return true;
                }
                return false;
            }

            // "*" — match up to the next "." in value.
            if (pattern[pi] == '*')
            {
                var afterStar = pi + 1;

                // Try every advance up to (but not including) the next '.' in value.
                for (var advance = vi; advance <= value.Length; advance++)
                {
                    if (advance > vi && advance - 1 < value.Length && value[advance - 1] == '.')
                        break;

                    if (MatchFrom(pattern, afterStar, value, advance))
                        return true;
                }
                return false;
            }

            // Literal character — must match exactly.
            if (vi >= value.Length || pattern[pi] != value[vi])
                return false;

            pi++;
            vi++;
        }

        // Pattern exhausted — must have consumed all of value.
        return vi == value.Length;
    }

    private static bool IsDoubleStar(string pattern, int index)
        => index + 1 < pattern.Length && pattern[index] == '*' && pattern[index + 1] == '*';

    /// <summary>Whether the <c>**</c> at the index has a dot or an end of the pattern on both sides.</summary>
    private static bool IsWholeParts(string pattern, int index)
        => IsDoubleStar(pattern, index)
           && (index == 0 || pattern[index - 1] == '.')
           && (index + 2 == pattern.Length || pattern[index + 2] == '.');
}
