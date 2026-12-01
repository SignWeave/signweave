using SignWeave.Cli.Diagnostics;
using SignWeave.Core.Diagnostics;
using Xunit;

namespace SignWeave.Cli.Tests.Diagnostics;

/// <summary>ADR 0021: --warnings-as-errors and the warnings baseline.</summary>
public sealed class DiagnosticGateTests
{
    private static readonly SignWeaveDiagnostic Problem = new(DiagnosticCatalog.RuntimeStatusResult, "Items.Create", "ProblemHttpResult has a runtime status …");
    private static readonly SignWeaveDiagnostic Merged = new(DiagnosticCatalog.ResponseBodiesMerged, "Items.Get", "status 200 declares …");

    [Fact]
    public void Without_Flags_Every_Warning_Is_Reported_And_Nothing_Fails()
    {
        var gate = DiagnosticGate.Evaluate([Problem, Merged], warningsAsErrors: false, baseline: null);

        Assert.False(gate.Failed);
        Assert.Equal([Problem, Merged], gate.Accepted);
        Assert.Empty(gate.Rejected);
    }

    [Fact]
    public void Warnings_As_Errors_Rejects_Every_Warning()
    {
        var gate = DiagnosticGate.Evaluate([Problem], warningsAsErrors: true, baseline: null);

        Assert.True(gate.Failed);
        Assert.Equal([Problem], gate.Rejected);
    }

    [Fact]
    public void Warnings_As_Errors_Without_Warnings_Passes()
        => Assert.False(DiagnosticGate.Evaluate([], warningsAsErrors: true, baseline: null).Failed);

    [Fact]
    public void Baseline_Accepts_Listed_Warnings_Rejects_New_Ones_And_Reports_Stale_Entries()
    {
        var baseline = WarningsBaseline.Parse(["SW2001 Items.Create", "SW3001 ChatHub.Gone"]);

        var gate = DiagnosticGate.Evaluate([Problem, Merged], warningsAsErrors: false, baseline);

        Assert.True(gate.Failed);
        Assert.Equal([Problem], gate.Accepted);
        Assert.Equal([Merged], gate.Rejected);
        Assert.Equal([new BaselineEntry("SW3001", "ChatHub.Gone")], gate.Stale);
    }

    [Fact]
    public void An_Entry_Accepts_Its_Code_For_Its_Subject_Only()
    {
        // #283: the subject is part of an entry. The same code on another operation is a new
        // warning, and the entry for the first one is stale.
        var elsewhere = new SignWeaveDiagnostic(DiagnosticCatalog.RuntimeStatusResult, "Orders.Create", "ProblemHttpResult has a runtime status …");
        var baseline = WarningsBaseline.Parse(["SW2001 Items.Create"]);

        var gate = DiagnosticGate.Evaluate([elsewhere], warningsAsErrors: false, baseline);

        Assert.True(gate.Failed);
        Assert.Empty(gate.Accepted);
        Assert.Equal([elsewhere], gate.Rejected);
        Assert.Equal([new BaselineEntry("SW2001", "Items.Create")], gate.Stale);
    }

    [Fact]
    public void Stale_Entries_Alone_Do_Not_Fail()
    {
        var baseline = WarningsBaseline.Parse(["SW2001 Items.Create", "SW3001 ChatHub.Gone"]);

        var gate = DiagnosticGate.Evaluate([Problem], warningsAsErrors: true, baseline);

        Assert.False(gate.Failed);
        Assert.Single(gate.Stale);
    }

    [Fact]
    public void Baseline_File_Ignores_Comments_And_Blank_Lines_And_Splits_At_The_First_Space()
    {
        var entries = WarningsBaseline.Parse(["# accepted", "", "   SW2001   Items.Create  ", "SW9002 workspace"]);

        Assert.Equal([new BaselineEntry("SW2001", "Items.Create"), new BaselineEntry("SW9002", "workspace")], entries);
    }

    private static readonly SignWeaveDiagnostic Remark = new(
        DiagnosticCatalog.OperationPatternPartlyRepeatsMethod, "operations.queries[App.Api.ReportsController.*]", "1 of the 3 actions …");

    [Fact]
    public void An_Info_Never_Fails_With_Warnings_As_Errors()
    {
        var gate = DiagnosticGate.Evaluate([Remark], warningsAsErrors: true, baseline: null);

        Assert.False(gate.Failed);
        Assert.Equal([Remark], gate.Infos);
        Assert.Empty(gate.Accepted);
        Assert.Empty(gate.Rejected);
    }

    [Fact]
    public void An_Info_Needs_No_Baseline_Entry_And_Is_Never_Written_Into_One()
    {
        var gate = DiagnosticGate.Evaluate([Problem, Remark], warningsAsErrors: true, WarningsBaseline.Parse(["SW2001 Items.Create"]));

        Assert.False(gate.Failed);
        Assert.Equal([Remark], gate.Infos);
        Assert.Equal([Problem], gate.Accepted);
        Assert.DoesNotContain("SW5006", WarningsBaseline.Format([Problem, Remark]));
    }

    [Fact]
    public void Formatted_Baseline_Is_Sorted_Deduplicated_And_Round_Trips()
    {
        var text = WarningsBaseline.Format([Merged, Problem, Problem]);
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);

        Assert.StartsWith("#", lines[0]);
        Assert.Equal(["SW2001 Items.Create", "SW2004 Items.Get"], lines.Where(l => !l.StartsWith('#')));
        Assert.Equal([new BaselineEntry("SW2001", "Items.Create"), new BaselineEntry("SW2004", "Items.Get")], WarningsBaseline.Parse(lines));
    }
}
