using SignWeave.Cli.Diagnostics;
using SignWeave.Core.Diagnostics;
using Xunit;

namespace SignWeave.Cli.Tests.Diagnostics;

/// <summary>#359: how the diagnostics of a run are printed after the gate.</summary>
public sealed class WarningReportTests
{
    private static readonly SignWeaveDiagnostic Upload = new(DiagnosticCatalog.ResponseBodiesMerged, "Kiosk.Upload", "status 200 has two bodies …");
    private static readonly SignWeaveDiagnostic UploadAgain = new(DiagnosticCatalog.ResponseBodiesMerged, "Kiosk.Upload", "status 409 has two bodies …");
    private static readonly SignWeaveDiagnostic Lantern = new(DiagnosticCatalog.RuntimeStatusResult, "Lantern.Get", "ProblemHttpResult has a runtime status …");
    private static readonly SignWeaveDiagnostic Remark = new(
        DiagnosticCatalog.OperationPatternPartlyRepeatsMethod, "operations.queries[Beacon.*]", "1 of the 3 actions …");

    [Fact]
    public void Without_A_Baseline_Every_Warning_Is_Printed_In_Full()
    {
        var gate = DiagnosticGate.Evaluate([Remark, Upload], warningsAsErrors: false, baseline: null);

        Assert.Equal(
            ["info SW5006: operations.queries[Beacon.*]: 1 of the 3 actions …", "warning SW2004: Kiosk.Upload: status 200 has two bodies …"],
            WarningReport.Lines(gate, baseline: null));
    }

    [Fact]
    public void Warnings_As_Errors_Prints_Every_Warning_In_Full_As_An_Error()
    {
        var gate = DiagnosticGate.Evaluate([Upload], warningsAsErrors: true, baseline: null);

        Assert.Equal(["error SW2004: Kiosk.Upload: status 200 has two bodies …"], WarningReport.Lines(gate, baseline: null));
    }

    [Fact]
    public void An_Accepted_Warning_Is_One_Short_Line_And_A_New_One_Comes_Last_In_Full()
    {
        var baseline = WarningsBaseline.Parse(["SW2004 Kiosk.Upload", "SW3001 Vault.Gone"]);
        var gate = DiagnosticGate.Evaluate([Lantern, Remark, Upload, UploadAgain], warningsAsErrors: false, baseline);

        Assert.Equal(
            [
                "info SW5006: operations.queries[Beacon.*]: 1 of the 3 actions …",
                // Two warnings of one entry are one line.
                "accepted SW2004 Kiosk.Upload (baseline)",
                "info: warnings baseline entry 'SW3001 Vault.Gone' no longer occurs; remove it or run with --update-warnings-baseline.",
                "error SW2001: Lantern.Get: ProblemHttpResult has a runtime status …",
            ],
            WarningReport.Lines(gate, baseline));
    }

    [Fact]
    public void An_Update_Prints_In_Full_What_It_Accepts_Now()
    {
        var listedBefore = WarningsBaseline.Parse(["SW2004 Kiosk.Upload"]);
        var written = WarningsBaseline.Parse(["SW2001 Lantern.Get", "SW2004 Kiosk.Upload"]);
        var gate = DiagnosticGate.Evaluate([Lantern, Upload], warningsAsErrors: false, written);

        Assert.Equal(
            ["accepted SW2004 Kiosk.Upload (baseline)", "warning SW2001: Lantern.Get: ProblemHttpResult has a runtime status …"],
            WarningReport.Lines(gate, written, listedBefore));
    }

    [Fact]
    public void The_First_Update_Prints_Every_Warning_In_Full()
    {
        var written = WarningsBaseline.Parse(["SW2004 Kiosk.Upload"]);
        var gate = DiagnosticGate.Evaluate([Upload], warningsAsErrors: true, written);

        Assert.Equal(["warning SW2004: Kiosk.Upload: status 200 has two bodies …"], WarningReport.Lines(gate, written, listedBefore: []));
    }
}
