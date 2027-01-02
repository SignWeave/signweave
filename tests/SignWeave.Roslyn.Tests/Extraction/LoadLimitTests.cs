using System.Diagnostics;
using SignWeave.Roslyn.Extraction;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>#453: the limits for loading a backend, and how the processes of a load are found and ended.</summary>
public sealed class LoadLimitTests
{
    [Theory]
    [InlineData(null, 600)]
    [InlineData(" ", 600)]
    [InlineData("1200", 1200)]
    [InlineData("604800", 604800)]
    public void The_Limit_Is_Ten_Minutes_Or_What_The_Variable_Says(string? value, int seconds)
        => Assert.Equal(TimeSpan.FromSeconds(seconds), LoadLimit.Parse(value));

    [Fact]
    public void Zero_Is_No_Limit() => Assert.Equal(Timeout.InfiniteTimeSpan, LoadLimit.Parse("0"));

    [Theory]
    [InlineData("10m")]
    [InlineData("-1")]
    [InlineData("1.5")]
    [InlineData("604801")]
    public void Anything_Else_Is_An_Error_That_Names_The_Variable(string value)
        => Assert.Contains($"SIGNWEAVE_LOAD_TIMEOUT is '{value}'", Assert.Throws<ArgumentException>(() => LoadLimit.Parse(value)).Message, StringComparison.Ordinal);

    [Fact]
    public async Task A_Process_That_Does_Not_End_In_Time_Is_Stopped()
    {
        var watch = Stopwatch.StartNew();

        Assert.Null(await DesignTimeBuild.RunAsync(Waiting(), TimeSpan.FromSeconds(1), CancellationToken.None));

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(60), watch.Elapsed.ToString());
    }

    [Fact]
    public async Task A_Cancelled_Process_Is_Stopped_And_The_Cancellation_Goes_On()
    {
        using var cancelled = new CancellationTokenSource(TimeSpan.FromSeconds(1));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => DesignTimeBuild.RunAsync(Waiting(), Timeout.InfiniteTimeSpan, cancelled.Token));
    }

    [Fact]
    public void The_Children_Of_A_Process_Are_Found_With_Their_Command_Lines()
    {
        using var child = Process.Start(Waiting())!;
        try
        {
            var found = BuildHosts.Children(Environment.ProcessId).Single(c => c.Id == child.Id);

            Assert.Contains(OperatingSystem.IsWindows() ? "127.0.0.1" : "127", found.CommandLine, StringComparison.Ordinal);
            Assert.DoesNotContain(BuildHosts.Children(child.Id), c => c.Id == child.Id);
        }
        finally
        {
            child.Kill(entireProcessTree: true);
        }
    }

    [Fact]
    public async Task The_Host_Of_A_Load_That_Gives_Up_Ends_With_The_Last_Load_That_Runs_Beside_It()
    {
        // Nobody but the shell reads its last argument.
        const string Name = "Microsoft.CodeAnalysis.Workspaces.MSBuild.BuildHost";
        using var host = Process.Start(OperatingSystem.IsWindows()
            ? new ProcessStartInfo("cmd", $"/c \"ping -n 127 127.0.0.1 >nul & rem {Name}\"") { UseShellExecute = false, CreateNoWindow = true }
            : new ProcessStartInfo("sh", ["-c", $"sleep 127; : {Name}"]) { UseShellExecute = false })!;
        try
        {
            using (BuildHosts.Track())
            {
                using (var givesUp = BuildHosts.Track())
                    givesUp.Stop();
                Assert.False(host.HasExited);
            }

            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(100));
            await host.WaitForExitAsync(limit.Token);
        }
        finally
        {
            host.Kill(entireProcessTree: true);
        }
    }

    /// <summary>A process that does nothing for two minutes.</summary>
    private static ProcessStartInfo Waiting()
        => (OperatingSystem.IsWindows() ? new ProcessStartInfo("ping", ["-n", "127", "127.0.0.1"]) : new ProcessStartInfo("sleep", ["127"])) switch
        {
            var start => new ProcessStartInfo(start.FileName, start.ArgumentList)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            },
        };
}
