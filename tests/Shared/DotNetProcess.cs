using System.Diagnostics;
using System.Text;

// Xunit's types are written out: some of the projects this file is linked into have the
// namespace as a global using, where a using directive here would be flagged as unnecessary.
namespace SignWeave.Tests.Shared;

/// <summary>
/// Runs the <c>dotnet</c> command, for every test that needs it (#427). A command that hangs
/// fails its test with what it printed, instead of holding up the run.
/// </summary>
/// <remarks>
/// Nothing here goes back to the caller's context after a wait: xUnit can limit the threads its
/// tests run on, and the output is read, and a command stopped, also while all of them are busy.
/// </remarks>
internal static class DotNetProcess
{
    /// <summary>
    /// How long a command may take before it counts as hung. With <see cref="WatchTime"/> and <see cref="OutputWait"/> it
    /// stays below 300 seconds, the xUnit timeout of the tests that run one build of a generated client:
    /// xUnit fails such a test without the output, and lets the command go on.
    /// </summary>
    private static readonly TimeSpan DefaultLimit = TimeSpan.FromMinutes(4);

    /// <summary>
    /// How long to wait for the end of the output once the command is over. The output ends when
    /// the last process that holds it is gone, and a command can leave one behind.
    /// </summary>
    private static readonly TimeSpan OutputWait = TimeSpan.FromSeconds(30);

    /// <summary>
    /// How long a command that reached its limit is watched before it is stopped, to tell one
    /// that waits from one that is only slow.
    /// </summary>
    private static readonly TimeSpan WatchTime = TimeSpan.FromSeconds(3);

    /// <summary>
    /// No build uses a process that outlives it and serves other builds of the user too: a worker
    /// node or the server of MSBuild, or the compiler server. What another build left in such a
    /// process can hold up this one: a worker node of an earlier run still holds that run's
    /// SignWeave.Build task assembly (same assembly identity), and a build that attaches to it
    /// hangs. The messages are in English, so a test can look for them.
    /// </summary>
    private static readonly (string Name, string Value)[] CommonEnvironment =
    [
        ("MSBUILDDISABLENODEREUSE", "1"),
        ("MSBUILDUSESERVER", "0"),
        ("DOTNET_CLI_USE_MSBUILD_SERVER", "false"),
        ("UseSharedCompilation", "false"),
        ("DOTNET_CLI_UI_LANGUAGE", "en"),
    ];

    /// <summary>Runs <c>dotnet</c> and returns what came of it, also when the exit code is not 0.</summary>
    /// <param name="arguments">The command line after <c>dotnet</c>.</param>
    /// <param name="limit">
    /// The time after which the command is stopped, with every process it started, and the test
    /// fails with the output until then. Four minutes when it is not given.
    /// </param>
    /// <param name="workingDirectory">Where the command runs, if not where the tests do.</param>
    /// <param name="environment">Environment variables for this command.</param>
    public static async Task<DotNetResult> RunAsync(
        string arguments,
        TimeSpan? limit = null,
        string? workingDirectory = null,
        params (string Name, string Value)[] environment)
    {
        var start = new ProcessStartInfo("dotnet", arguments)
        {
            WorkingDirectory = workingDirectory ?? string.Empty,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var (name, value) in CommonEnvironment.Concat(environment))
            start.Environment[name] = value;

        using var process = Process.Start(start) ?? throw new InvalidOperationException("Failed to start dotnet.");
        // Both at the same time: the command blocks when the pipe of a stream that nobody reads is full.
        var stdout = new CapturedStream(process.StandardOutput);
        var stderr = new CapturedStream(process.StandardError);

        var allowed = limit ?? DefaultLimit;
        var finished = await EndsWithinAsync(process.WaitForExitAsync(), allowed).ConfigureAwait(false);
        var end = "was stopped";
        var activity = "";
        if (!finished)
        {
            activity = await ActivityAsync(process).ConfigureAwait(false);
            if (process.HasExited)
                end = FormattableString.Invariant($"ended by itself after that, with exit code {process.ExitCode}");
            Stop(process);
        }
        var outputEnded = await EndsWithinAsync(Task.WhenAll(stdout.End, stderr.End), OutputWait).ConfigureAwait(false);

        if (!finished)
        {
            Xunit.Assert.Fail(
                $"dotnet {arguments} did not finish within {allowed} and {end}.\n"
                + activity
                + (outputEnded ? "" : StillHeld + "\n")
                + DotNetResult.Describe(stdout.Text, stderr.Text));
        }
        return new DotNetResult(process.ExitCode, stdout.Text, stderr.Text);
    }

    /// <summary>As <see cref="RunAsync"/>, and fails with the output when the exit code is not 0.</summary>
    /// <inheritdoc cref="RunAsync" path="/param"/>
    public static async Task<DotNetResult> SucceedAsync(
        string arguments,
        TimeSpan? limit = null,
        string? workingDirectory = null,
        params (string Name, string Value)[] environment)
    {
        var result = await RunAsync(arguments, limit, workingDirectory, environment).ConfigureAwait(false);
        Xunit.Assert.True(result.ExitCode == 0, $"dotnet {arguments} failed with exit code {result.ExitCode}.\n{result.Output}");
        return result;
    }

    /// <summary>Part of the failure when a process outlived the command that was stopped.</summary>
    internal const string StillHeld = "(A process that it started still runs and holds the output.)";

    /// <summary>
    /// The processes of builds that are as young as the command, with the processor time each used
    /// just now: <c>dotnet</c>, and the C# compiler, which is a process of its own here. A command
    /// that waits for something uses none; one that is only slow does. Those of other commands that
    /// run at the same time are listed as well.
    /// </summary>
    private static async Task<string> ActivityAsync(Process command)
    {
        var before = Sample(command);
        await Task.Delay(WatchTime).ConfigureAwait(false);
        var after = Sample(command);
        var text = new StringBuilder().AppendLine(Invariant($"{Watched} {WatchTime.TotalSeconds} s after the limit, and since each started (commands that ran at the same time are included):"));
        foreach (var (id, (name, age, cpu)) in after.OrderBy(p => p.Value.Age))
        {
            var used = before.TryGetValue(id, out var earlier) ? cpu - earlier.Cpu : cpu;
            text.AppendLine(Invariant($"  {name} ({id}), {(id == command.Id ? "the command itself" : $"started {age.TotalSeconds:F0} s after the command")}: {used.TotalSeconds:F1} s, {cpu.TotalSeconds:F1} s in all"));
        }
        return text.ToString();
    }

    /// <summary>Part of the failure of a command that was stopped: what its processes did just before.</summary>
    internal const string Watched = "Processor time of the dotnet and csc processes in the";

    private static Dictionary<int, (string Name, TimeSpan Age, TimeSpan Cpu)> Sample(Process command)
    {
        var sample = new Dictionary<int, (string, TimeSpan, TimeSpan)>();
        Process[] processes;
        try
        {
            processes = [.. Process.GetProcessesByName("dotnet"), .. Process.GetProcessesByName("csc")];
        }
        catch (InvalidOperationException)
        {
            return sample; // The system did not list them. The command is stopped all the same.
        }
        foreach (var process in processes)
        {
            using (process)
            {
                try
                {
                    var age = process.StartTime - command.StartTime;
                    if (age >= TimeSpan.Zero)
                        sample[process.Id] = (process.ProcessName, age, process.TotalProcessorTime);
                }
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
                {
                    // It ended, or belongs to somebody else.
                }
            }
        }
        return sample;
    }

    private static string Invariant(FormattableString text) => FormattableString.Invariant(text);

    private static void Stop(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (AggregateException)
        {
            // Not every process of the tree could be stopped. The test fails with the output
            // anyway, which says more about the hang than this exception.
        }
    }

    private static async Task<bool> EndsWithinAsync(Task task, TimeSpan limit)
    {
        try
        {
            await task.WaitAsync(limit).ConfigureAwait(false);
            return true;
        }
        catch (TimeoutException)
        {
            return false;
        }
    }

    /// <summary>A stream of the process, read as it is written, so there is a text before the stream ends.</summary>
    private sealed class CapturedStream
    {
        private readonly StringBuilder _text = new();

        public CapturedStream(StreamReader reader) => End = ReadAsync(reader);

        public Task End { get; }

        public string Text
        {
            get
            {
                lock (_text)
                    return _text.ToString();
            }
        }

        private async Task ReadAsync(StreamReader reader)
        {
            var buffer = new char[4096];
            int count;
            while ((count = await reader.ReadAsync(buffer).ConfigureAwait(false)) > 0)
            {
                lock (_text)
                    _text.Append(buffer, 0, count);
            }
        }
    }
}

/// <summary>What a command of <see cref="DotNetProcess"/> ended with.</summary>
internal sealed record DotNetResult(int ExitCode, string Stdout, string Stderr)
{
    /// <summary>Both streams, for the message of a failure.</summary>
    public string Output => Describe(Stdout, Stderr);

    internal static string Describe(string stdout, string stderr) => $"stdout:\n{stdout}\n\nstderr:\n{stderr}";
}
