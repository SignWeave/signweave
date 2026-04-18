namespace SignWeave.Cli.Commands;

internal static class HelpText
{
    public static void WriteTo(TextWriter writer)
    {
        writer.WriteLine("signweave — generate typed clients for ASP.NET REST + SignalR APIs.");
        writer.WriteLine();
        writer.WriteLine("Usage:");
        writer.WriteLine("    signweave generate --project <csproj> [--target <name>] [--out <dir>]");
        writer.WriteLine();
        writer.WriteLine("Commands:");
        writer.WriteLine("    generate      Extract IR from an ASP.NET project and emit clients.");
        writer.WriteLine();
        writer.WriteLine("Options:");
        writer.WriteLine("    --project <csproj>    Path to the backend csproj (required).");
        writer.WriteLine("    --target <name>       Output adapter (typescript|dotnet|vue|react; default: typescript).");
        writer.WriteLine("    --out <dir>           Output directory (default: ./generated).");
        writer.WriteLine("    --config <path>       Optional signweave.yaml config for filter/rename rules.");
        writer.WriteLine("    -h, --help            Show this help and exit.");
    }
}
