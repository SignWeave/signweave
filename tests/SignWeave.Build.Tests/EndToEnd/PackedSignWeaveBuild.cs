using System.Diagnostics;
using Xunit;

namespace SignWeave.Build.Tests.EndToEnd;

/// <summary>
/// The tests that consume the packed SignWeave.Build share one pack and run one after the other.
/// </summary>
[CollectionDefinition(Name)]
public sealed class PackedSignWeaveBuildCollection : ICollectionFixture<PackedSignWeaveBuild>
{
    public const string Name = "Packed SignWeave.Build";
}

/// <summary>
/// Packs SignWeave.Build once for the tests that consume it, without touching the repo's own build
/// output (#113). The pack rebuilds the project and every project it references with the test
/// version, so all of it goes to a temp folder (<c>--artifacts-path</c>): in place, a later
/// <c>dotnet pack --no-build</c> would ship assemblies carrying the test version.
/// </summary>
public sealed class PackedSignWeaveBuild : IAsyncLifetime
{
    public const string Version = "1.0.0-e2e";

    private static readonly TimeSpan ProcessTimeout = TimeSpan.FromMinutes(5);

    /// <summary>Temp root of this run; deleted when the tests of the class are done.</summary>
    public string WorkRoot { get; } = Path.Combine(Path.GetTempPath(), "signweave-build-e2e-" + Guid.NewGuid());

    /// <summary>The local feed that holds the packed SignWeave.Build.</summary>
    public string FeedDir => Path.Combine(WorkRoot, "local-feed");

    public string PackagePath => Path.Combine(FeedDir, $"SignWeave.Build.{Version}.nupkg");

    /// <summary>SignWeave.Templates, packed with the same version (#82).</summary>
    public string TemplatesPackagePath => Path.Combine(FeedDir, $"SignWeave.Templates.{Version}.nupkg");

    public string RepoRoot { get; } = LocateRepoRoot();

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(FeedDir);
        var artifacts = Path.Combine(WorkRoot, "artifacts");
        foreach (var project in new[] { "SignWeave.Build", "SignWeave.Templates" })
        {
            var path = Path.Combine(RepoRoot, "src", project, project + ".csproj");
            await RunDotnetAsync($"pack \"{path}\" -c Release -o \"{FeedDir}\" --artifacts-path \"{artifacts}\" --nologo /p:Version={Version}");
        }
    }

    public Task DisposeAsync()
    {
        try
        {
            if (Directory.Exists(WorkRoot))
                Directory.Delete(WorkRoot, recursive: true);
        }
        catch
        {
            // best effort
        }
        return Task.CompletedTask;
    }

    /// <summary>
    /// Runs <c>dotnet</c>, returns its standard output, and fails with its output on a non-zero
    /// exit code or a timeout. The messages are in English, so a test can look for them.
    /// MSBuild node reuse is off: a worker node left over from an earlier run still holds that
    /// run's SignWeave.Build task assembly (same assembly identity), and a build that attaches
    /// to it hangs.
    /// </summary>
    public static async Task<string> RunDotnetAsync(string args)
    {
        var (exitCode, output) = await RunDotnetAllowingFailureAsync(args);
        if (exitCode != 0)
            Assert.Fail($"dotnet {args} failed with exit code {exitCode}.\n{output}");
        return output;
    }

    /// <summary>As <see cref="RunDotnetAsync"/>, with the exit code instead of failing on one that is not 0.</summary>
    public static async Task<(int ExitCode, string Output)> RunDotnetAllowingFailureAsync(string args)
    {
        var psi = new ProcessStartInfo("dotnet", args)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        psi.Environment["DOTNET_CLI_UI_LANGUAGE"] = "en";

        using var process = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start dotnet.");
        // Both streams are read while the process runs; reading one to its end first can
        // deadlock once the other one's pipe is full.
        var output = Task.WhenAll(process.StandardOutput.ReadToEndAsync(), process.StandardError.ReadToEndAsync());

        using var timeout = new CancellationTokenSource(ProcessTimeout);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            Assert.Fail($"dotnet {args} did not finish within {ProcessTimeout.TotalMinutes} minutes.\n{await ReadAsync(output)}");
        }

        var text = await ReadAsync(output);
        return (process.ExitCode, process.ExitCode == 0 && output.IsCompletedSuccessfully ? output.Result[0] : text);
    }

    /// <summary>
    /// The output of an exited process, for a failure message. The streams end only when the
    /// last process holding the pipes is gone, and a build can leave one behind (a compiler
    /// server, a worker node), so the wait is bounded.
    /// </summary>
    private static async Task<string> ReadAsync(Task<string[]> output)
    {
        if (await Task.WhenAny(output, Task.Delay(TimeSpan.FromSeconds(30))) != output)
        {
            // Disposing the process ends the reads later; that failure is of no interest.
            _ = output.ContinueWith(static t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            return "(output not available: another process still holds the pipes)";
        }

        var streams = await output;
        return $"stdout:\n{streams[0]}\n\nstderr:\n{streams[1]}";
    }

    private static string LocateRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "SignWeave.slnx")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate repo root (SignWeave.slnx) from " + AppContext.BaseDirectory);
    }
}
