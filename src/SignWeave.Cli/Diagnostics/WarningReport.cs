using SignWeave.Core.Diagnostics;

namespace SignWeave.Cli.Diagnostics;

/// <summary>
/// The lines on stderr that report a run's diagnostics after the gate (ADR 0021, #359).
/// </summary>
internal static class WarningReport
{
    /// <summary>
    /// Infos come first, in full. Without a baseline every warning is printed in full, as
    /// <c>warning …</c> or, under <c>--warnings-as-errors</c>, <c>error …</c>. With a baseline a
    /// warning it accepts is one short line, <c>accepted SW2004 Kiosk.Upload (baseline)</c>: its
    /// text was read when it was accepted, and the full text of six accepted warnings would bury a
    /// new one. Stale entries follow, and the warnings the baseline does not accept come last, in
    /// full, so that a new warning is what stands right before the line that fails the run.
    /// </summary>
    /// <param name="gate">The outcome of the gate.</param>
    /// <param name="baseline">The baseline the gate applied, or null.</param>
    /// <param name="listedBefore">
    /// Under <c>--update-warnings-baseline</c>, the entries the file had before this run wrote it
    /// (empty when there was no file). A warning the run accepts only now is printed in full, as a
    /// <c>warning</c>, after the short lines: the update is where it is accepted, so it is read
    /// there. Null otherwise.
    /// </param>
    public static IEnumerable<string> Lines(
        GateResult gate,
        IReadOnlyList<BaselineEntry>? baseline,
        IReadOnlyList<BaselineEntry>? listedBefore = null)
    {
        foreach (var info in gate.Infos)
            yield return $"info {info}";

        if (baseline is null)
        {
            foreach (var accepted in gate.Accepted)
                yield return $"warning {accepted}";
        }
        else
        {
            var known = listedBefore is null
                ? gate.Accepted
                : gate.Accepted.Where(d => listedBefore.Any(e => WarningsBaseline.Matches(e, d))).ToList();
            // Two warnings of one code and subject are one baseline entry, so they are one line.
            foreach (var (code, subject) in known.Select(d => (d.Code, d.Subject)).Distinct())
                yield return $"accepted {code} {subject} (baseline)";
            foreach (var added in gate.Accepted.Except(known))
                yield return $"warning {added}";
        }

        foreach (var stale in gate.Stale)
        {
            // An info is not checked against the baseline, so its entry is no stale warning (ADR 0039);
            // an error fails the run before the baseline is read (#260).
            var severity = DiagnosticCatalog.All.FirstOrDefault(d => d.Code == stale.Code)?.Severity;
            yield return severity switch
            {
                DiagnosticSeverity.Info => $"info: warnings baseline entry '{stale.Code} {stale.Subject}' is for an info, which needs no baseline entry; remove it.",
                DiagnosticSeverity.Error => $"info: warnings baseline entry '{stale.Code} {stale.Subject}' is for an error, which no baseline accepts; remove it.",
                _ => $"info: warnings baseline entry '{stale.Code} {stale.Subject}' no longer occurs; remove it or run with --update-warnings-baseline.",
            };
        }

        foreach (var rejected in gate.Rejected)
            yield return $"error {rejected}";
    }
}
