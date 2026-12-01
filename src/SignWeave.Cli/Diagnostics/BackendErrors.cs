using SignWeave.Roslyn.Extraction;

namespace SignWeave.Cli.Diagnostics;

/// <summary>Prints the errors of a backend that cannot be read (#260), in the form of the warnings.</summary>
internal static class BackendErrors
{
    /// <summary>
    /// The exit code of a run whose backend cannot be read (ADR 0021, addendum): neither a failure of
    /// the run's own (1) nor an unreadable command line (2), so a pipeline tells "regenerate" from
    /// "the backend is broken".
    /// </summary>
    public const int ExitCode = 3;

    /// <summary>Writes <c>error SW9003: Backend.csproj: …</c> per error and a closing line; returns <see cref="ExitCode"/>.</summary>
    public static int Report(UnreadableBackendException exception, TextWriter stderr)
    {
        foreach (var error in exception.Errors)
            stderr.WriteLine($"error {error}");
        stderr.WriteLine(
            $"error: the backend cannot be read well enough to trust a client of it ({exception.Errors.Count} error(s)); nothing was written. "
            + "No flag or warnings baseline accepts these errors: fix them, then run again.");
        return ExitCode;
    }
}
