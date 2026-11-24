namespace SignWeave.Cli.Cli;

internal sealed record CliOptions
{
    public string? Project { get; init; }
    /// <summary>A consumer from the config, or an adapter id. Null: every configured consumer, else typescript (ADR 0022).</summary>
    public string? Target { get; init; }

    /// <summary>Output directory. Null: the consumer's configured <c>output</c>, else <c>./generated</c>.</summary>
    public string? Out { get; init; }

    public string? Config { get; init; }
    public bool Help { get; init; }

    /// <summary>Fail the run (exit 1, nothing written) on any warning (ADR 0021).</summary>
    public bool WarningsAsErrors { get; init; }

    /// <summary>Accepted warnings; any warning not listed fails the run (ADR 0021).</summary>
    public string? WarningsBaseline { get; init; }

    /// <summary>Write the current warnings into <see cref="WarningsBaseline"/> instead of checking them.</summary>
    public bool UpdateWarningsBaseline { get; init; }

    /// <summary>Write nothing; compare the output folder with what the run would write and fail (exit 1) on a difference (#198).</summary>
    public bool Check { get; init; }
}

internal sealed record ParsedCli(CliOptions Options, IReadOnlyList<string> Errors);
