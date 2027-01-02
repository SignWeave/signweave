using System.Runtime.InteropServices;

namespace SignWeave.Cli.Cli;

/// <summary>
/// Ctrl+C, and the signal a CI system ends a job with (#453). The first one cancels the run, which
/// ends the processes it started; a run that has not ended a little later is ended, and so is one
/// that gets a second signal.
/// </summary>
internal sealed class Interruption : IDisposable
{
    /// <summary>What a shell reports for a command that Ctrl+C ended.</summary>
    public const int ExitCode = 130;

    private static readonly TimeSpan Grace = TimeSpan.FromSeconds(10);

    private readonly CancellationTokenSource _cancelled = new();
    private readonly CancellationTokenSource _ended = new();
    private readonly PosixSignalRegistration[] _registrations;

    public Interruption()
        => _registrations = [PosixSignalRegistration.Create(PosixSignal.SIGINT, Handle), PosixSignalRegistration.Create(PosixSignal.SIGTERM, Handle)];

    public CancellationToken Token => _cancelled.Token;

    /// <summary>Says that the run was interrupted; returns <see cref="ExitCode"/>.</summary>
    public static int Report(TextWriter stderr)
    {
        stderr.WriteLine("error: cancelled; nothing was written.");
        return ExitCode;
    }

    public void Dispose()
    {
        foreach (var registration in _registrations)
            registration.Dispose();
        // The run is over: whatever this process does next has its time.
        _ended.Cancel();
        _ended.Dispose();
        _cancelled.Dispose();
    }

    private void Handle(PosixSignalContext context)
    {
        // Without Cancel, the runtime ends the process, as it does without this class.
        if (_cancelled.IsCancellationRequested)
            return;
        context.Cancel = true;
        _ = Task.Delay(Grace, _ended.Token).ContinueWith(
            static _ => Environment.Exit(ExitCode), CancellationToken.None, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);
        _cancelled.Cancel();
    }
}
