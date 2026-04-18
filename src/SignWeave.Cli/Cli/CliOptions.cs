namespace SignWeave.Cli.Cli;

internal sealed record CliOptions
{
    public string? Project { get; init; }
    public string Target { get; init; } = "typescript";
    public string Out { get; init; } = "./generated";
    public string? Config { get; init; }
    public bool Help { get; init; }
}

internal sealed record ParsedCli(CliOptions Options, IReadOnlyList<string> Errors);
