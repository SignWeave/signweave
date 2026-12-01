using SignWeave.Core.Diagnostics;

namespace SignWeave.Cli.Diagnostics;

/// <summary>
/// The outcome of checking a run's warnings: <see cref="Accepted"/> ones are reported as warnings,
/// <see cref="Rejected"/> ones fail the run, <see cref="Stale"/> baseline entries are reported only.
/// <see cref="Infos"/> are reported and never fail (ADR 0039).
/// </summary>
internal sealed record GateResult(
    IReadOnlyList<SignWeaveDiagnostic> Accepted,
    IReadOnlyList<SignWeaveDiagnostic> Rejected,
    IReadOnlyList<BaselineEntry> Stale)
{
    /// <summary>The infos of the run: neither <c>--warnings-as-errors</c> nor a baseline applies to them.</summary>
    public IReadOnlyList<SignWeaveDiagnostic> Infos { get; init; } = [];

    public bool Failed => Rejected.Count > 0;
}

/// <summary>Applies <c>--warnings-as-errors</c> and <c>--warnings-baseline</c> (ADR 0021).</summary>
internal static class DiagnosticGate
{
    /// <summary>
    /// With a baseline, warnings it lists are accepted and every other warning is rejected — the
    /// baseline is itself the strict mode. Without one, <paramref name="warningsAsErrors"/> rejects
    /// every warning; otherwise all are accepted. An info is neither: it is reported and needs no
    /// baseline entry (ADR 0039).
    /// </summary>
    public static GateResult Evaluate(
        IReadOnlyList<SignWeaveDiagnostic> diagnostics,
        bool warningsAsErrors,
        IReadOnlyList<BaselineEntry>? baseline)
        => Warnings(diagnostics.Where(d => !d.IsInfo).ToList(), warningsAsErrors, baseline) with { Infos = diagnostics.Where(d => d.IsInfo).ToList() };

    private static GateResult Warnings(
        IReadOnlyList<SignWeaveDiagnostic> diagnostics,
        bool warningsAsErrors,
        IReadOnlyList<BaselineEntry>? baseline)
    {
        if (baseline is not null)
        {
            var accepted = diagnostics.Where(d => baseline.Any(e => WarningsBaseline.Matches(e, d))).ToList();
            var rejected = diagnostics.Where(d => !baseline.Any(e => WarningsBaseline.Matches(e, d))).ToList();
            var stale = baseline.Where(e => !diagnostics.Any(d => WarningsBaseline.Matches(e, d))).Distinct().ToList();
            return new GateResult(accepted, rejected, stale);
        }

        return warningsAsErrors
            ? new GateResult([], diagnostics, [])
            : new GateResult(diagnostics, [], []);
    }
}
