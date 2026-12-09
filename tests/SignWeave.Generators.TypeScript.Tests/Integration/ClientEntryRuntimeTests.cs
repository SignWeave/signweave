using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #88: the entry point of the TypeScript family, <c>create&lt;Backend&gt;Client</c> in
/// <c>client.ts</c>, run in Node against a hosted backend (<see cref="HubBackends.Entry"/>): one
/// adapter and one token source for the REST clients, the hub URLs as the .NET façade resolves
/// them, and one connection per hub that every consumer shares, started once, restarted with the
/// current token.
/// </summary>
public sealed class ClientEntryRuntimeTests
{
    private static async Task<string[]> RunAsync(string body, string? backendSource = null)
    {
        backendSource ??= HubBackends.Entry;
        var files = RecordedRequests.Generate(InlineBackend.Compile(backendSource));
        await using var backend = await InlineBackend.HostAsync(backendSource, listen: true);
        var script = $$"""
            import { LogLevel } from "@microsoft/signalr";
            import { createBackendClient, ok, type BackendClientOptions } from "./client";
            import { refusedStatus } from "./hub-client";
            import { createHttpAdapter } from "./runtime/http-client";
            import type { HttpAdapter } from "./runtime/http-adapter";

            const url = "{{backend.BaseUrl}}";
            const quiet: NonNullable<BackendClientOptions["configureHubs"]> = builder => { builder.configureLogging(LogLevel.None); };
            function print(...values: unknown[]): void {
                console.log(values.map(v => typeof v === "string" ? v : JSON.stringify(v)).join(" "));
            }
            function message(action: () => unknown): string {
                try {
                    action();
                    return "no error";
                } catch (e) {
                    return e instanceof Error ? `${e.name}: ${e.message}` : String(e);
                }
            }

            // Not every test uses every import.
            export { refusedStatus, createHttpAdapter, quiet, message, ok };
            export type { HttpAdapter };

            async function main(): Promise<void> {
            {{body}}
            }

            main().catch((e: unknown) => print("failed:", e instanceof Error ? e.message : e));
            """;
        var output = await Task.Run(() => TypeScriptCheck.Run(
            [.. files.Select(f => (f.RelativePath, f.Contents)), ("main.ts", script)], "main.ts"));
        return output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    [TypeScriptFact]
    public async Task The_Rest_Clients_Share_One_Adapter_That_Asks_For_The_Token_Per_Request()
    {
        var lines = await RunAsync("""
            let token: string | undefined = "ann";
            const client = createBackendClient({
                baseUrl: url,
                accessTokenFactory: () => token,
                headers: () => ({ "X-Trace": "t1", Authorization: "Basic other" }),
            });
            print("me", await client.rest.me.get());
            token = "bob";
            print("me", await client.rest.me.get());
            print("trace", await ok(client.rest.stats.trace()));
            token = undefined;
            print("me", await client.rest.me.get());
            print("trace", await ok(client.rest.stats.trace()));

            const seen: string[] = [];
            const shipped = createHttpAdapter({ baseUrl: url });
            const own: HttpAdapter = {
                request(input) {
                    seen.push(input.headers?.["Authorization"] ?? "none");
                    return shipped.request(input);
                },
            };
            const mine = createBackendClient({ baseUrl: url, adapter: own, accessTokenFactory: async () => "eve" });
            print("own adapter", await mine.rest.me.get(), seen.join(","));
            print("refused", message(() => createBackendClient({ baseUrl: url, adapter: own, credentials: "include" })));
            """);

        Assert.Equal(
            [
                """me {"status":200,"body":"ann"}""",
                """me {"status":200,"body":"bob"}""",
                "trace t1|Bearer bob",
                """me {"status":401}""",
                "trace t1|Basic other",
                """own adapter {"status":200,"body":"eve"} Bearer eve""",
                "refused TypeError: credentials applies to the HTTP adapter SignWeave ships; an adapter of yours (adapter) sets it itself.",
            ],
            lines);
    }

    /// <summary>
    /// #369: onResponse goes to the shipped adapter, and its context's request has the token that
    /// went out; what it marks reaches the caller as handled: true. Next to an adapter of one's
    /// own it is refused, as the other options of the shipped adapter are.
    /// </summary>
    [TypeScriptFact]
    public async Task OnResponse_Reaches_The_Shipped_Adapter_And_Is_Refused_Next_To_An_Own_One()
    {
        var lines = await RunAsync("""
            const seen: string[] = [];
            const client = createBackendClient({
                baseUrl: url,
                accessTokenFactory: () => "ann",
                onResponse: ({ request, response, operation }) => {
                    seen.push(`${operation.action} ${response.status} ${request.headers?.["Authorization"] ?? "none"}`);
                    return "handled";
                },
            });
            print("me", await client.rest.me.get(), seen.join(","));

            const own: HttpAdapter = createHttpAdapter({ baseUrl: url });
            print("refused", message(() => createBackendClient({ baseUrl: url, adapter: own, onResponse: () => undefined } as never)));
            """);

        Assert.Equal(
            [
                """me {"status":200,"body":"ann","handled":true} get 200 Bearer ann""",
                "refused TypeError: onResponse applies to the HTTP adapter SignWeave ships; an adapter of yours (adapter) sets it itself.",
            ],
            lines);
    }

    /// <summary>
    /// #360: next to an adapter of one's own, baseUrl may be left out. The REST requests go through
    /// the adapter and its url; a hub without baseUrl needs its url, and its start says so where it
    /// has none. A caller without types that leaves out both gets a message that names them.
    /// </summary>
    [TypeScriptFact]
    public async Task BaseUrl_May_Be_Left_Out_Next_To_An_Adapter_Of_Ones_Own()
    {
        var lines = await RunAsync("""
            const shipped = createHttpAdapter({ baseUrl: url });
            const own: HttpAdapter = {
                request: input => shipped.request(input),
                url: (path, query) => "https://own.example" + path + (query === undefined ? "" : "?q"),
            };
            const client = createBackendClient({ adapter: own, accessTokenFactory: () => "ann", configureHubs: quiet });
            print("rest", await client.rest.me.get(), client.rest.me.get.url());

            const hub = client.hubs.secure;
            try {
                await hub.start();
                print("started");
            } catch (e) {
                print("refused", e instanceof Error ? `${e.name}: ${e.message}` : String(e), hub.state, hub.error === e);
            }

            const withUrl = createBackendClient({ adapter: own, accessTokenFactory: () => "bob", configureHubs: quiet, hubs: { secure: { url: url + "/live/secure" } } });
            await withUrl.hubs.secure.start();
            print("hub url", await withUrl.hubs.secure.client.who());
            await withUrl.stop();

            print("no types", message(() => createBackendClient({} as never)));
            """);

        Assert.Equal(
            [
                """rest {"status":200,"body":"ann"} https://own.example/me""",
                "refused TypeError: The hub secure has no URL: set baseUrl, or hubs.secure.url. Disconnected true",
                "hub url bob",
                "no types TypeError: baseUrl is required unless an adapter of yours is given (adapter).",
            ],
            lines);
    }

    [TypeScriptFact]
    public async Task A_Hub_Is_One_Connection_For_Every_Consumer_Started_Once_And_Restarted_With_The_Current_Token()
    {
        var lines = await RunAsync("""
            let token: string | undefined = "ann";
            const client = createBackendClient({ baseUrl: url, accessTokenFactory: () => token, configureHubs: quiet });
            const first = client.hubs.secure;
            const second = client.hubs.secure;
            print("created", first === second, first.state, first.connectionId);

            await Promise.all([first.start(), second.start()]);
            print("started", first.state, await second.client.who(), await ok(client.rest.stats.connections()));

            const notices: string[] = [];
            const off = first.client.onNotice(text => notices.push(text));
            await second.client.echo("hello");
            off();

            const states: string[] = [];
            const unsubscribe = first.onStateChanged(state => states.push(state));
            token = "bob";
            await second.restart();
            print("restarted", await first.client.who(), await ok(client.rest.stats.connections()), states, notices);
            unsubscribe();

            await client.stop();
            print("stopped", first.state, first.error === undefined);

            token = undefined;
            try {
                await first.start();
                print("started without a token");
            } catch (e) {
                print("refused", refusedStatus(e), first.state, refusedStatus(first.error));
            }

            token = "cyd";
            const starting = first.start();
            await first.stop();
            await starting;
            print("stopped while connecting", first.state, first.error === undefined);
            """);

        Assert.Equal(
            [
                "created true Disconnected null",
                "started Connected ann 1",
                """restarted bob 2 ["Disconnected","Connecting","Connected"] ["hello"]""",
                "stopped Disconnected true",
                "refused 401 Disconnected 401",
                "stopped while connecting Disconnected true",
            ],
            lines);
    }

    [TypeScriptFact]
    public async Task A_Hub_Whose_Path_Could_Not_Be_Read_Is_There_And_Its_Start_Says_What_To_Set()
    {
        var lines = await RunAsync("""
            const client = createBackendClient({ baseUrl: url, accessTokenFactory: () => "ann", configureHubs: quiet });
            const hub = client.hubs.secure;
            const notices: string[] = [];
            hub.client.onNotice(text => notices.push(text));
            print("there", hub.state, hub.error === undefined);
            try {
                await hub.start();
                print("started");
            } catch (e) {
                print("refused", e instanceof Error ? `${e.name}: ${e.message}` : String(e), hub.state, hub.error === e);
            }

            const configured = createBackendClient({ baseUrl: url, accessTokenFactory: () => "bob", configureHubs: quiet, hubs: { secure: { path: "/live/secure" } } });
            await configured.hubs.secure.start();
            print("with a path", await configured.hubs.secure.client.who());
            await configured.stop();
            """, HubBackends.EntryUnreadablePath);

        Assert.Equal(
            [
                "there Disconnected true",
                "refused TypeError: The path of the hub secure could not be read from the backend's MapHub call (warning SW3007): set hubs.secure.path or hubs.secure.url in the options. Disconnected true",
                "with a path bob",
            ],
            lines);
    }

    [TypeScriptFact]
    public async Task A_Hub_Url_Is_Resolved_As_The_DotNet_Facade_Resolves_It()
    {
        var lines = await RunAsync("""
            const token = () => "ann";
            const byPath = createBackendClient({ baseUrl: url + "/", accessTokenFactory: token, configureHubs: quiet, hubs: { secure: { path: "live/secure" } } });
            await byPath.hubs.secure.start();
            print("path", await byPath.hubs.secure.client.who());
            await byPath.stop();

            const byUrl = createBackendClient({ baseUrl: "http://unused.invalid", accessTokenFactory: token, configureHubs: quiet, hubs: { secure: { url: url + "/live/secure" } } });
            await byUrl.hubs.secure.start();
            print("url", await byUrl.hubs.secure.client.who());
            await byUrl.stop();

            for (const path of ["", "//other.invalid/live/secure", "https://other.invalid/live/secure"])
                print(message(() => createBackendClient({ baseUrl: url, hubs: { secure: { path } } }).hubs.secure));
            """);

        Assert.Equal(
            [
                "path ann",
                "url ann",
                "TypeError: hubs.secure.path is a path behind baseUrl, and '' is empty: leave hubs.secure.path out for the path read from the backend.",
                "TypeError: hubs.secure.path is a path behind baseUrl, and '//other.invalid/live/secure' names a host (a URL without its scheme): set hubs.secure.url to the hub's whole URL.",
                "TypeError: hubs.secure.path is a path behind baseUrl, and 'https://other.invalid/live/secure' is an absolute URL: set hubs.secure.url for a hub at a URL of its own.",
            ],
            lines);
    }
}
