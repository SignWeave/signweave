namespace SignWeave.Cli.Cli;

internal static class CliParser
{
    /// <summary>A check writes nothing, so it can't also write the warnings baseline (#198).</summary>
    public const string CheckWithUpdateBaseline =
        "--check cannot be combined with --update-warnings-baseline: a check writes nothing. Update the baseline in a run without --check.";

    /// <summary>The flags only <c>generate</c> takes; <c>inspect</c> writes nothing and gates nothing.</summary>
    private static readonly HashSet<string> GenerateOnly = new(StringComparer.Ordinal)
    {
        "--out", "--warnings-as-errors", "--warnings-baseline", "--update-warnings-baseline", "--check",
    };

    /// <summary>The flags only <c>inspect</c> takes (#83, #409).</summary>
    private static readonly HashSet<string> InspectOnly = new(StringComparer.Ordinal) { "--explain", "--summary", "--json" };

    public static ParsedCli Parse(string[] args)
    {
        var errors = new List<string>();
        var options = new CliOptions();

        if (args.Length == 0)
            return new ParsedCli(options with { Help = true }, errors);

        // Help shortcut anywhere in args.
        if (args.Any(a => a is "-h" or "--help"))
            return new ParsedCli(options with { Help = true }, errors);

        // Only as the first argument: behind a command it is an option the command does not have.
        if (args[0] == "--version")
            return new ParsedCli(options with { Version = true }, errors);

        var command = args[0];
        if (command is not ("generate" or "inspect"))
        {
            errors.Add($"unknown command: '{command}' (expected 'generate' or 'inspect').");
            return new ParsedCli(options, errors);
        }

        string? project = null;
        string? target = null;
        string? output = null;
        string? config = null;
        var warningsAsErrors = false;
        string? warningsBaseline = null;
        var updateWarningsBaseline = false;
        var check = false;
        var explain = false;
        string? explainFilter = null;
        var summary = false;
        var json = false;

        for (var i = 1; i < args.Length; i++)
        {
            if (command == "inspect" && GenerateOnly.Contains(args[i]))
            {
                errors.Add($"{args[i]} applies to 'generate'; 'inspect' writes nothing.");
                if (args[i] is "--out" or "--warnings-baseline" && i + 1 < args.Length)
                    i++;
                continue;
            }
            if (command == "generate" && InspectOnly.Contains(args[i]))
            {
                errors.Add($"{args[i]} applies to 'inspect': signweave inspect {(args[i] == "--summary" ? "--summary" : "--explain [<symbol>]")} --project <csproj>.");
                continue;
            }

            switch (args[i])
            {
                case "--project":
                    if (i + 1 >= args.Length)
                    {
                        errors.Add("--project requires a value.");
                        break;
                    }

                    project = args[++i];
                    break;
                case "--target":
                    if (i + 1 >= args.Length)
                    {
                        errors.Add("--target requires a value.");
                        break;
                    }

                    target = args[++i];
                    break;
                case "--out":
                    if (i + 1 >= args.Length)
                    {
                        errors.Add("--out requires a value.");
                        break;
                    }

                    output = args[++i];
                    break;
                case "--config":
                    if (i + 1 >= args.Length)
                    {
                        errors.Add("--config requires a value.");
                        break;
                    }

                    config = args[++i];
                    break;
                case "--warnings-as-errors":
                    warningsAsErrors = true;
                    break;
                case "--warnings-baseline":
                    if (i + 1 >= args.Length)
                    {
                        errors.Add("--warnings-baseline requires a value.");
                        break;
                    }

                    warningsBaseline = args[++i];
                    break;
                case "--update-warnings-baseline":
                    updateWarningsBaseline = true;
                    break;
                case "--check":
                    check = true;
                    break;
                case "--explain":
                    explain = true;
                    // An optional value: what to explain. A flag after it is the next option.
                    if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
                        explainFilter = args[++i];
                    break;
                case "--summary":
                    summary = true;
                    break;
                case "--json":
                    json = true;
                    break;
                default:
                    errors.Add($"unknown argument: '{args[i]}'.");
                    break;
            }
        }

        if (string.IsNullOrEmpty(project))
            errors.Add("--project is required.");
        if (updateWarningsBaseline && warningsBaseline is null)
            errors.Add("--update-warnings-baseline requires --warnings-baseline <file>.");
        if (check && updateWarningsBaseline)
            errors.Add(CheckWithUpdateBaseline);
        if (command == "inspect" && !explain && !summary)
            errors.Add("inspect needs --explain or --summary: signweave inspect --explain [<symbol>] --project <csproj>, or signweave inspect --summary --project <csproj>.");
        if (explain && summary)
            errors.Add("--summary cannot be combined with --explain: each is a report of its own. Run inspect once per report.");

        return new ParsedCli(
            new CliOptions
            {
                Command = command,
                Project = project,
                Target = target,
                Out = output,
                Config = config,
                WarningsAsErrors = warningsAsErrors,
                WarningsBaseline = warningsBaseline,
                UpdateWarningsBaseline = updateWarningsBaseline,
                Check = check,
                Explain = explain,
                ExplainFilter = explainFilter,
                Summary = summary,
                Json = json,
            },
            errors);
    }
}
