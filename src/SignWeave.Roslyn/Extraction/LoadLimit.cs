using System.Globalization;

namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// How long the run waits for the process that loads the backend without hearing from it (#453).
/// It is a limit for silence and not for the whole load: a large solution may take as long as it
/// needs, while every step it finishes starts the time again.
/// </summary>
internal static class LoadLimit
{
    /// <summary>
    /// An environment variable, because the limit belongs to the machine and not to the project,
    /// and the CLI and the build read it alike. In seconds; 0 waits without a limit.
    /// </summary>
    public const string Variable = "SIGNWEAVE_LOAD_TIMEOUT";

    /// <summary>Far longer than one project takes to evaluate or to build, also on a busy machine.</summary>
    public static readonly TimeSpan Default = TimeSpan.FromMinutes(10);

    /// <exception cref="ArgumentException">The variable has a value that is no number of seconds.</exception>
    public static TimeSpan FromEnvironment() => Parse(Environment.GetEnvironmentVariable(Variable));

    internal static TimeSpan Parse(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return Default;
        if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) || seconds > MaxSeconds)
            throw new ArgumentException($"{Variable} is '{value}'. Set it to a whole number of seconds up to {MaxSeconds}, or to 0 to wait without a limit.");
        return seconds == 0 ? Timeout.InfiniteTimeSpan : TimeSpan.FromSeconds(seconds);
    }

    // A timer takes at most about 24 days.
    private const int MaxSeconds = 7 * 24 * 60 * 60;
}
