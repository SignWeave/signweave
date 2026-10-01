using SignWeave.Cli.Diagnostics;
using SignWeave.Core.Diagnostics;
using Xunit;

namespace SignWeave.Cli.Tests.Diagnostics;

/// <summary>ADR 0021: --warnings-as-errors and the warnings baseline.</summary>
public sealed class DiagnosticGateTests
{
    private static readonly SignWeaveDiagnostic FileOmitted = new(DiagnosticCatalog.FileResponseOmitted, "Items.GetImage", "returns a file …");
    private static readonly SignWeaveDiagnostic Merged = new(DiagnosticCatalog.ResponseBodiesMerged, "Items.Get", "status 200 declares …");

    [Fact]
    public void Without_Flags_Every_Warning_Is_Reported_And_Nothing_Fails()
    {
        var gate = DiagnosticGate.Evaluate([FileOmitted, Merged], warningsAsErrors: false, baseline: null);

        Assert.False(gate.Failed);
        Assert.Equal([FileOmitted, Merged], gate.Accepted);
        Assert.Empty(gate.Rejected);
    }

    [Fact]
    public void Warnings_As_Errors_Rejects_Every_Warning()
    {
        var gate = DiagnosticGate.Evaluate([FileOmitted], warningsAsErrors: true, baseline: null);

        Assert.True(gate.Failed);
        Assert.Equal([FileOmitted], gate.Rejected);
    }

    [Fact]
    public void Warnings_As_Errors_Without_Warnings_Passes()
        => Assert.False(DiagnosticGate.Evaluate([], warningsAsErrors: true, baseline: null).Failed);

    [Fact]
    public void Baseline_Accepts_Listed_Warnings_Rejects_New_Ones_And_Reports_Stale_Entries()
    {
        var baseline = WarningsBaseline.Parse(["SW2002 Items.GetImage", "SW3001 ChatHub.Gone"]);

        var gate = DiagnosticGate.Evaluate([FileOmitted, Merged], warningsAsErrors: false, baseline);

        Assert.True(gate.Failed);
        Assert.Equal([FileOmitted], gate.Accepted);
        Assert.Equal([Merged], gate.Rejected);
        Assert.Equal([new BaselineEntry("SW3001", "ChatHub.Gone")], gate.Stale);
    }

    [Fact]
    public void Stale_Entries_Alone_Do_Not_Fail()
    {
        var baseline = WarningsBaseline.Parse(["SW2002 Items.GetImage", "SW3001 ChatHub.Gone"]);

        var gate = DiagnosticGate.Evaluate([FileOmitted], warningsAsErrors: true, baseline);

        Assert.False(gate.Failed);
        Assert.Single(gate.Stale);
    }

    [Fact]
    public void Baseline_File_Ignores_Comments_And_Blank_Lines_And_Splits_At_The_First_Space()
    {
        var entries = WarningsBaseline.Parse(["# accepted", "", "   SW2002   Items.GetImage  ", "SW9002 workspace"]);

        Assert.Equal([new BaselineEntry("SW2002", "Items.GetImage"), new BaselineEntry("SW9002", "workspace")], entries);
    }

    [Fact]
    public void Formatted_Baseline_Is_Sorted_Deduplicated_And_Round_Trips()
    {
        var text = WarningsBaseline.Format([Merged, FileOmitted, FileOmitted]);
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);

        Assert.StartsWith("#", lines[0]);
        Assert.Equal(["SW2002 Items.GetImage", "SW2004 Items.Get"], lines.Where(l => !l.StartsWith('#')));
        Assert.Equal([new BaselineEntry("SW2002", "Items.GetImage"), new BaselineEntry("SW2004", "Items.Get")], WarningsBaseline.Parse(lines));
    }
}
