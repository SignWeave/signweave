using SignWeave.Core.Diagnostics;

namespace SignWeave.Cli.Diagnostics;

/// <summary>An accepted warning in a warnings baseline: its code and its subject.</summary>
internal sealed record BaselineEntry(string Code, string Subject);

/// <summary>
/// The warnings baseline file (ADR 0021): one accepted warning per line as <c>CODE subject</c>;
/// blank lines and lines starting with <c>#</c> are ignored.
/// </summary>
internal static class WarningsBaseline
{
    public static IReadOnlyList<BaselineEntry> Parse(IEnumerable<string> lines)
    {
        var entries = new List<BaselineEntry>();
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
                continue;

            var split = line.IndexOfAny([' ', '\t']);
            entries.Add(split < 0
                ? new BaselineEntry(line, string.Empty)
                : new BaselineEntry(line[..split], line[(split + 1)..].Trim()));
        }
        return entries;
    }

    public static string Format(IEnumerable<SignWeaveDiagnostic> diagnostics)
    {
        // An info needs no entry (ADR 0039).
        var lines = diagnostics
            .Where(d => !d.IsInfo)
            .Select(d => $"{d.Code} {d.Subject}")
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal);
        return "# SignWeave warnings baseline: accepted warnings, one 'CODE subject' per line (docs/diagnostics.md).\n"
            + string.Concat(lines.Select(l => l + "\n"));
    }

    public static bool Matches(BaselineEntry entry, SignWeaveDiagnostic diagnostic)
        => entry.Code == diagnostic.Code && entry.Subject == diagnostic.Subject;
}
