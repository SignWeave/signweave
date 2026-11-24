namespace SignWeave.Cli.Cli;

internal static class CliParser
{
    /// <summary>A check writes nothing, so it can't also write the warnings baseline (#198).</summary>
    public const string CheckWithUpdateBaseline =
        "--check cannot be combined with --update-warnings-baseline: a check writes nothing. Update the baseline in a run without --check.";

    public static ParsedCli Parse(string[] args)
    {
        var errors = new List<string>();
        var options = new CliOptions();

        if (args.Length == 0)
            return new ParsedCli(options with { Help = true }, errors);

        // Help shortcut anywhere in args.
        if (args.Any(a => a is "-h" or "--help"))
            return new ParsedCli(options with { Help = true }, errors);

        // Command — must be `generate` in v1.
        var command = args[0];
        if (command != "generate")
        {
            errors.Add($"unknown command: '{command}' (expected 'generate').");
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

        for (var i = 1; i < args.Length; i++)
        {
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

        return new ParsedCli(
            new CliOptions
            {
                Project = project,
                Target = target,
                Out = output,
                Config = config,
                WarningsAsErrors = warningsAsErrors,
                WarningsBaseline = warningsBaseline,
                UpdateWarningsBaseline = updateWarningsBaseline,
                Check = check,
            },
            errors);
    }
}
