namespace SignWeave.Cli.Commands;

internal static class HelpText
{
    public static void WriteTo(TextWriter writer)
    {
        writer.WriteLine("signweave — generate typed clients for ASP.NET REST + SignalR APIs.");
        writer.WriteLine();
        writer.WriteLine("Usage:");
        writer.WriteLine("    signweave generate --project <csproj> [--target <name>] [--out <dir>] [--config <path>]");
        writer.WriteLine("                       [--warnings-as-errors] [--warnings-baseline <file> [--update-warnings-baseline]]");
        writer.WriteLine("                       [--check]");
        writer.WriteLine();
        writer.WriteLine("Commands:");
        writer.WriteLine("    generate      Extract IR from an ASP.NET project and emit clients.");
        writer.WriteLine();
        writer.WriteLine("Options:");
        writer.WriteLine("    --project <csproj>    Path to the backend csproj (required).");
        writer.WriteLine("    --target <name>       A consumer from --config, or an adapter (typescript|dotnet|vue|react).");
        writer.WriteLine("                          Default: every consumer in --config, else typescript.");
        writer.WriteLine("    --out <dir>           Output directory (default: the consumer's 'output', else ./generated).");
        writer.WriteLine("                          Takes one target: with several consumers, combine it with --target.");
        writer.WriteLine("    --config <path>       Optional signweave.yaml: consumers, filters, serialization overrides.");
        writer.WriteLine("    --warnings-as-errors  Fail (exit 1, nothing written) on any warning.");
        writer.WriteLine("    --warnings-baseline <file>");
        writer.WriteLine("                          Accept the warnings listed in <file> ('CODE subject' per line);");
        writer.WriteLine("                          any other warning fails the run. See docs/diagnostics.md.");
        writer.WriteLine("    --update-warnings-baseline");
        writer.WriteLine("                          Write the current warnings into the baseline file, then generate.");
        writer.WriteLine("    --check               Write nothing. Compare the output directory with what the run would write");
        writer.WriteLine("                          and exit with 1 when a file is changed, missing or stale. For CI, when the");
        writer.WriteLine("                          generated files are committed. Not with --update-warnings-baseline.");
        writer.WriteLine("    -h, --help            Show this help and exit.");
    }
}
