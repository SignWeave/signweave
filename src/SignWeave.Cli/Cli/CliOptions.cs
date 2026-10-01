namespace SignWeave.Cli.Cli;

internal sealed record CliOptions
{
    public string? Project { get; init; }
    public string Target { get; init; } = "typescript";
    public string Out { get; init; } = "./generated";
    public string? Config { get; init; }
    public bool Help { get; init; }

    /// <summary>Fail the run (exit 1, nothing written) on any warning (ADR 0021).</summary>
    public bool WarningsAsErrors { get; init; }

    /// <summary>Accepted warnings; any warning not listed fails the run (ADR 0021).</summary>
    public string? WarningsBaseline { get; init; }

    /// <summary>Write the current warnings into <see cref="WarningsBaseline"/> instead of checking them.</summary>
    public bool UpdateWarningsBaseline { get; init; }
}

internal sealed record ParsedCli(CliOptions Options, IReadOnlyList<string> Errors);
