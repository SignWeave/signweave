using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// Takes a generated TypeScript hub client to a real SignalR hub. The backend is an
/// <see cref="InlineBackend"/> that listens on a local port; a script builds a connection with
/// <c>@microsoft/signalr</c> in Node, hands it to the generated <c>create&lt;Hub&gt;HubClient</c>,
/// calls and subscribes, and prints one line per result. The test compares the lines.
/// </summary>
/// <remarks>
/// It runs the plain TypeScript client; the Vue composable and the React hook hand the same
/// client out, built over a connection of their own, and need a component to run in, so they
/// are type-checked instead. The connection is SignalR's default (WebSockets, with the
/// <c>ws</c> package in Node), and the script stops it before it ends.
/// </remarks>
internal static class HubRoundTrip
{
    /// <summary>
    /// Generates the TypeScript client for <paramref name="source"/>, hosts the backend and runs
    /// <paramref name="body"/> in an async function, where <c>url</c> is the backend's address
    /// (no trailing slash), <c>connect(path)</c> builds a connection to one of its hubs (stopped when
    /// the script ends), and
    /// <c>print(...values)</c> writes a line. Returns the lines.
    /// </summary>
    /// <param name="source">The backend.</param>
    /// <param name="imports">The script's imports, e.g. of <c>./hub-client</c>.</param>
    /// <param name="body">The statements of the script.</param>
    public static Task<string[]> RunAsync(string source, string imports, string body) => RunAsync(source, null, imports, body);

    /// <summary>The same for a backend whose <c>signweave.yaml</c> says something itself.</summary>
    /// <param name="source">The backend.</param>
    /// <param name="config">The backend's <c>signweave.yaml</c>.</param>
    /// <param name="imports">The script's imports, e.g. of <c>./hub-client</c>.</param>
    /// <param name="body">The statements of the script.</param>
    public static async Task<string[]> RunAsync(string source, SignWeave.Config.SignWeaveConfig? config, string imports, string body)
    {
        var files = RecordedRequests.Generate(InlineBackend.Compile(source), config);
        await using var backend = await InlineBackend.HostAsync(source, listen: true);
        var script = $$"""
            import { HubConnectionBuilder, LogLevel, type HubConnection } from "@microsoft/signalr";
            {{imports}}

            const url = "{{backend.BaseUrl}}";
            const connections: HubConnection[] = [];
            function connect(path: string): HubConnection {
                const connection = new HubConnectionBuilder().withUrl(url + path).configureLogging(LogLevel.None).build();
                connections.push(connection);
                return connection;
            }
            function print(...values: unknown[]): void {
                console.log(values.map(v => typeof v === "string" ? v : JSON.stringify(v)).join(" "));
            }

            async function main(): Promise<void> {
            {{body}}
            }

            main()
                .catch((e: unknown) => print("failed:", e instanceof Error ? e.message : e))
                .finally(() => Promise.all(connections.map(c => c.stop())));
            """;

        // The backend answers on thread-pool threads while Node runs.
        var output = await Task.Run(() => TypeScriptCheck.Run([.. files.Select(f => (f.RelativePath, f.Contents)), ("main.ts", script)], "main.ts"));
        return output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }
}
