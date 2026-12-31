namespace SignWeave.Cli.Cli;

internal sealed record CliOptions
{
    /// <summary><c>generate</c> or <c>inspect</c> (#83).</summary>
    public string Command { get; init; } = "generate";

    /// <summary><c>inspect --explain</c>: say why each symbol is in the client or not (#83).</summary>
    public bool Explain { get; init; }

    /// <summary>What <c>--explain</c> is narrowed to: a part of a symbol's full name, or a pattern with <c>*</c>. Null: everything.</summary>
    public string? ExplainFilter { get; init; }

    /// <summary><c>inspect --summary</c>: count each target's operations, by controller, and its hubs (#409).</summary>
    public bool Summary { get; init; }

    /// <summary><c>inspect --json</c>: the report as JSON instead of text.</summary>
    public bool Json { get; init; }

    public string? Project { get; init; }
    /// <summary>A consumer from the config, or an adapter id. Null: every configured consumer, else typescript (ADR 0022).</summary>
    public string? Target { get; init; }

    /// <summary>Output directory. Null: the consumer's configured <c>output</c>, else <c>./generated</c>.</summary>
    public string? Out { get; init; }

    public string? Config { get; init; }
    public bool Help { get; init; }

    /// <summary><c>signweave --version</c>: print the version of the tool and do nothing else (#407).</summary>
    public bool Version { get; init; }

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
