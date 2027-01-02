using System.Diagnostics;
using System.Globalization;
using SignWeave.Cli.Cli;
using Xunit;

namespace SignWeave.Cli.Tests.EndToEnd;

/// <summary>#453: Ctrl+C reaches the run as a cancellation, and the process does not end before the run does.</summary>
public sealed class InterruptionTests
{
    [UnixFact]
    public async Task Ctrl_C_Cancels_The_Token()
    {
        using var interruption = new Interruption();
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = interruption.Token.Register(cancelled.SetResult);

        // To this test process itself; without the class the signal ends it.
        using var kill = Process.Start("kill", ["-INT", Environment.ProcessId.ToString(CultureInfo.InvariantCulture)]);

        await cancelled.Task.WaitAsync(TimeSpan.FromMinutes(1));
        // Disposing it cancels the delayed exit, which would end the process of all the tests.
    }

    /// <summary>A Windows process cannot send Ctrl+C to itself alone: every process of the console gets it.</summary>
    private sealed class UnixFactAttribute : FactAttribute
    {
        public UnixFactAttribute()
        {
            if (OperatingSystem.IsWindows())
                Skip = "Windows sends Ctrl+C to every process of the console.";
        }
    }
}
