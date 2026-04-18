namespace SignWeave.Config;

/// <summary>
/// Simple glob pattern matching for fully-qualified type names.
/// Supports <c>*</c> (matches one name segment, stops at <c>.</c>) and
/// <c>**</c> (matches any number of segments including zero, crossing <c>.</c>).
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
            // "**" — match zero or more segments, crossing dots.
            if (pattern[pi] == '*' && pi + 1 < pattern.Length && pattern[pi + 1] == '*')
            {
                var afterStar = pi + 2;

                // Skip an optional trailing "." in the pattern so "Foo.**" matches "Foo.Bar"
                // by letting ** consume "Bar" (not ".Bar").
                var skippedSeparator = false;
                if (afterStar < pattern.Length && pattern[afterStar] == '.')
                {
                    afterStar++;
                    skippedSeparator = true;
                }

                // Try every possible remaining position in value.
                for (var advance = vi; advance <= value.Length; advance++)
                {
                    if (MatchFrom(pattern, afterStar, value, advance))
                        return true;
                }

                // If we skipped a ".", also try the path where ** doesn't cross it.
                // This allows "Foo.**" to match "Foo" exactly (zero segments).
                if (skippedSeparator)
                {
                    return MatchFrom(pattern, pi + 2, value, vi);
                }

                return false;
            }

            // Lookahead: if this is a "." followed by "**", let the ** handler deal with it
            if (pattern[pi] == '.' && pi + 2 < pattern.Length && pattern[pi + 1] == '*' && pattern[pi + 2] == '*')
            {
                // Jump directly to the ** handler
                pi++;
                continue;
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
}
