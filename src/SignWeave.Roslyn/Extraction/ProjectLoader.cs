using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.MSBuild;
using SignWeave.Core.Diagnostics;

namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// Opens the backend's project in a workspace, and gives up where its build host stops answering
/// (#453). Roslyn waits for an answer without a limit and ignores a cancellation once a request is
/// sent (dotnet/roslyn#82814), so the wait ends here and the build host is stopped.
/// </summary>
internal static class ProjectLoader
{
    // How long a stopped load gets to end before the workspace is disposed under it.
    private static readonly TimeSpan EndOfLoad = TimeSpan.FromSeconds(5);

    /// <param name="workspace">The workspace, which the caller disposes.</param>
    /// <param name="projectPath">The project.</param>
    /// <param name="limit">How long the build host may be silent (<see cref="LoadLimit"/>).</param>
    /// <param name="cancellationToken">Ends the wait at once.</param>
    /// <exception cref="UnreadableBackendException"><c>SW9011</c>: the build host did not answer in time.</exception>
    public static async Task<Project> OpenAsync(MSBuildWorkspace workspace, string projectPath, TimeSpan limit, CancellationToken cancellationToken)
    {
        using var silence = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        silence.CancelAfter(limit);
        var progress = new Steps(() => silence.CancelAfter(limit));
        using var hosts = BuildHosts.Track();

        // On the thread pool: the limit holds as well where the load blocks its thread.
        var load = Task.Run(() => workspace.OpenProjectAsync(projectPath, progress, cancellationToken), CancellationToken.None);
        try
        {
            return await load.WaitAsync(silence.Token);
        }
        catch (OperationCanceledException) when (silence.IsCancellationRequested)
        {
            // It can have finished at the last moment.
            if (load.IsCompletedSuccessfully && !cancellationToken.IsCancellationRequested)
                return await load;

            // Before the stop: Roslyn reports the step it interrupts as a finished one.
            var last = progress.Last;
            hosts.Stop();
            // Without its build host the load ends with an error, which says nothing new.
            await Task.WhenAny(load, Task.Delay(EndOfLoad, CancellationToken.None));
            _ = load.ContinueWith(static t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);

            cancellationToken.ThrowIfCancellationRequested();
            throw new UnreadableBackendException([new SignWeaveDiagnostic(
                DiagnosticCatalog.ProjectLoadTimedOut,
                Path.GetFileName(projectPath),
                $"MSBuild, which loads the project in a process of its own, has not answered for {limit.TotalSeconds.ToString(CultureInfo.InvariantCulture)} seconds and was stopped. "
                + last
                + " A target of the project that waits for something (a prompt, a lock, a server) runs in this load too. "
                + $"On a machine that needs longer, set the environment variable {LoadLimit.Variable} to a higher number of seconds, or to 0 to wait without a limit.")]);
        }
    }

    /// <summary>Hears of every step the load finishes, and keeps the last one for the message.</summary>
    private sealed class Steps(Action finished) : IProgress<ProjectLoadProgress>
    {
        private volatile string? _last;

        public string Last => _last is { } last
            ? $"The last step it finished was {last}."
            : "It finished no step, not even the evaluation of the project.";

        public void Report(ProjectLoadProgress value)
        {
            var step = value.Operation switch
            {
                ProjectLoadOperation.Evaluate => "the evaluation",
                ProjectLoadOperation.Build => "the design-time build",
                _ => "reading the result",
            };
            _last = $"{step} of {Path.GetFileName(value.FilePath)}" + (string.IsNullOrEmpty(value.TargetFramework) ? "" : $" ({value.TargetFramework})");
            try
            {
                finished();
            }
            catch (ObjectDisposedException)
            {
                // A step of a load nobody waits for any more.
            }
        }
    }
}
