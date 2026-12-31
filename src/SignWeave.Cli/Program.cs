using SignWeave.Cli.Cli;
using SignWeave.Cli.Commands;
using SignWeave.Output;

var parsed = CliParser.Parse(args);

if (parsed.Options.Help)
{
    HelpText.WriteTo(Console.Out);
    return 0;
}

if (parsed.Options.Version)
{
    Console.Out.WriteLine(ToolVersion.Current);
    return 0;
}

if (parsed.Errors.Count > 0)
{
    foreach (var err in parsed.Errors)
        Console.Error.WriteLine("error: " + err);
    HelpText.WriteTo(Console.Error);
    return 2;
}

return parsed.Options.Command == "inspect"
    ? await InspectCommand.RunAsync(parsed.Options, Console.Out, Console.Error)
    : await GenerateCommand.RunAsync(parsed.Options, Console.Out, Console.Error);
