namespace SignWeave.Config;

/// <summary>"Did you mean" suggestions for config keys (SW5001) and <c>Targets</c> strings (SW5003).</summary>
public static class Spelling
{
    /// <summary>
    /// The candidate nearest to <paramref name="value"/>, ignoring case, or <c>null</c> when none is
    /// close enough (an edit distance of at most a quarter of the value's length, and at least 1).
    /// </summary>
    public static string? Suggest(string value, IEnumerable<string> candidates)
        => candidates
            .Select(c => (Candidate: c, Distance: Distance(value.ToLowerInvariant(), c.ToLowerInvariant())))
            .Where(c => c.Distance <= Math.Max(1, value.Length / 4))
            .OrderBy(c => c.Distance)
            .Select(c => c.Candidate)
            .FirstOrDefault();

    private static int Distance(string a, string b)
    {
        var previous = Enumerable.Range(0, b.Length + 1).ToArray();
        for (var i = 1; i <= a.Length; i++)
        {
            var current = new int[b.Length + 1];
            current[0] = i;
            for (var j = 1; j <= b.Length; j++)
                current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1), previous[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            previous = current;
        }
        return previous[b.Length];
    }
}
