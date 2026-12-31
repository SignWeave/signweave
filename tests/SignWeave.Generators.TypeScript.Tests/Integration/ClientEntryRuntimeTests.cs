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
    /// #402: fetch goes to the shipped adapter, for the REST requests with the token and the
    /// headers, and not to the hubs, whose HTTP is SignalR's. Next to an adapter of one's own it
    /// is refused, as the other options of the shipped adapter are.
    /// </summary>
    [TypeScriptFact]
    public async Task Fetch_Sends_The_Rest_Requests_And_Not_The_Hubs_And_Is_Refused_Next_To_An_Own_Adapter()
    {
        var lines = await RunAsync("""
            const sent: string[] = [];
            // As the browser's own fetch: it refuses to be called as a method of another object.
            const own = function (this: unknown, target: string, init: RequestInit): Promise<Response> {
                if (this !== undefined && this !== globalThis) throw new TypeError("Illegal invocation");
                const headers = init.headers as Record<string, string>;
                sent.push(`${init.method} ${target.slice(url.length)} ${headers["Authorization"]} ${headers["X-Trace"]}`);
                return fetch(target, init);
            };
            const client = createBackendClient({
                baseUrl: url,
                accessTokenFactory: () => "ann",
                headers: () => ({ "X-Trace": "t1" }),
                configureHubs: quiet,
                fetch: own,
            });
            print("me", await client.rest.me.get(), sent.join(","));
            await client.hubs.secure.start();
            print("hub", await client.hubs.secure.client.who(), sent.length);
            await client.stop();

            const adapter: HttpAdapter = createHttpAdapter({ baseUrl: url });
            print("refused", message(() => createBackendClient({ baseUrl: url, adapter, fetch: own } as never)));
            """);

        Assert.Equal(
            [
                """me {"status":200,"body":"ann"} GET /me Bearer ann t1""",
                "hub ann 1",
                "refused TypeError: fetch applies to the HTTP adapter SignWeave ships; an adapter of yours (adapter) sets it itself.",
            ],
            lines);
    }

    /// <summary>
    /// #402: what the documentation warns of. Next to an adapter, the entry point puts the token
    /// into the request's own headers, which win over those of the adapter. A shipped adapter
    /// passed as adapter that renews the token therefore repeats the request with the old one.
    /// The options at the entry point itself, or the token in the adapter's headers without
    /// accessTokenFactory, repeat it with the new one; a hub then gets its token through configure.
    /// </summary>
    [TypeScriptFact]
    public async Task A_Shipped_Adapter_Next_To_AccessTokenFactory_Repeats_A_Request_With_The_Old_Token()
    {
        var lines = await RunAsync("""
            let token = "old";
            let sent: string[] = [];
            const start = (): void => { token = "old"; sent = []; };
            const answer = async (_: string, init: RequestInit): Promise<Response> => {
                const authorization = (init.headers as Record<string, string>)["Authorization"] ?? "none";
                sent.push(authorization);
                return authorization === "Bearer new" ? Response.json("ann") : new Response(null, { status: 401 });
            };
            const renew = (): boolean => { token = "new"; return true; };
            const renewing = createHttpAdapter({ baseUrl: "", fetch: answer, headers: () => ({ Authorization: `Bearer ${token}` }), onUnauthorized: renew });

            start();
            const trap = createBackendClient({ adapter: renewing, accessTokenFactory: () => token });
            print("adapter and accessTokenFactory", await trap.rest.me.get(), sent.join(","));

            start();
            const options = createBackendClient({ baseUrl: "", fetch: answer, accessTokenFactory: () => token, onUnauthorized: renew });
            print("the options themselves", await options.rest.me.get(), sent.join(","));

            start();
            const alone = createBackendClient({
                baseUrl: url,
                adapter: renewing,
                configureHubs: quiet,
                hubs: { secure: { configure: builder => { builder.withUrl(`${url}/live/secure`, { accessTokenFactory: () => token }); } } },
            });
            print("the token in the adapter's headers", await alone.rest.me.get(), sent.join(","));
            await alone.hubs.secure.start();
            print("its hub", await alone.hubs.secure.client.who());
            await alone.stop();
            """);

        Assert.Equal(
            [
                """adapter and accessTokenFactory {"status":401} Bearer old,Bearer old""",
                """the options themselves {"status":200,"body":"ann"} Bearer old,Bearer new""",
                """the token in the adapter's headers {"status":200,"body":"ann"} Bearer old,Bearer new""",
                "its hub new",
            ],
            lines);
    }

    /// <summary>
    /// #401: shouldRefresh goes to the shipped adapter: the 401 of an operation it excludes is the
    /// caller's, and onResponse tells the answer to a repeated request by repeated. Next to an
    /// adapter of one's own it is refused, as the other options of the shipped adapter are.
    /// </summary>
    [TypeScriptFact]
    public async Task ShouldRefresh_Reaches_The_Shipped_Adapter_And_Is_Refused_Next_To_An_Own_One()
    {
        var lines = await RunAsync("""
            let token = "old";
            const sent: string[] = [];
            const seen: string[] = [];
            const client = createBackendClient({
                baseUrl: "",
                accessTokenFactory: () => token,
                fetch: async (target, init) => {
                    const authorization = (init.headers as Record<string, string>)["Authorization"] ?? "none";
                    sent.push(`${target} ${authorization}`);
                    return authorization === "Bearer new" ? Response.json("ann") : new Response(null, { status: 401 });
                },
                shouldRefresh: ({ request }) => request.headers?.["Authorization"] !== "Bearer none",
                onUnauthorized: () => { token = "new"; return true; },
                onResponse: ({ response, repeated }) => { seen.push(`${response.status} ${repeated ?? "-"}`); },
            });
            token = "none";
            print("excluded", await client.rest.me.get(), sent.splice(0).join(","), seen.splice(0).join(","));
            token = "old";
            print("eligible", await client.rest.me.get(), sent.join(","), seen.join(","));

            const own: HttpAdapter = createHttpAdapter({ baseUrl: url });
            print("refused", message(() => createBackendClient({ baseUrl: url, adapter: own, shouldRefresh: () => false } as never)));
            """);

        Assert.Equal(
            [
                """excluded {"status":401} /me Bearer none 401 -""",
                """eligible {"status":200,"body":"ann"} /me Bearer old,/me Bearer new 200 true""",
                "refused TypeError: shouldRefresh applies to the HTTP adapter SignWeave ships; an adapter of yours (adapter) sets it itself.",
            ],
            lines);
    }

    /// <summary>
    /// #432: sessionChanged of the client is the adapter's, also through the one that adds the token,
    /// and sessionKey goes to the shipped adapter. An adapter of one's own without sessionChanged
    /// says so: a call that did nothing would leave the requests of the user before to be repeated.
    /// </summary>
    [TypeScriptFact]
    public async Task SessionChanged_And_SessionKey_Reach_The_Adapter()
    {
        var lines = await RunAsync("""
            // A 401 that arrives after another user has signed in.
            async function late(options: Partial<BackendClientOptions>, signIn: (client: ReturnType<typeof createBackendClient>) => void): Promise<string> {
                let token = "ann";
                const sent: string[] = [];
                const fetch = async (_target: string, init: RequestInit): Promise<Response> => {
                    const authorization = (init.headers as Record<string, string>)["Authorization"] ?? "none";
                    sent.push(authorization);
                    if (authorization !== "Bearer ann") return Response.json("bob");
                    token = "bob";
                    signIn(client);
                    return new Response(null, { status: 401 });
                };
                const headers = () => ({ Authorization: `Bearer ${token}` });
                const client = options.adapter === undefined
                    ? createBackendClient({ baseUrl: "", accessTokenFactory: () => token, fetch, onUnauthorized: () => true, ...options })
                    : createBackendClient({ adapter: { ...createHttpAdapter({ baseUrl: "", headers, fetch, onUnauthorized: () => true }) } });
                return `${JSON.stringify(await client.rest.me.get())} ${sent.join(",")}`;
            }
            let id = "ann";
            print("unsaid", await late({}, () => undefined));
            print("said", await late({}, client => client.sessionChanged()));
            print("key", await late({ sessionKey: () => id }, () => { id = "bob"; }));
            print("own", await late({ adapter: createHttpAdapter({ baseUrl: "" }) }, client => client.sessionChanged()));

            let told = 0;
            const own: HttpAdapter = { request: () => Promise.reject(new Error("unused")), sessionChanged() { told += this === own ? 1 : 100; } };
            createBackendClient({ baseUrl: url, adapter: own }).sessionChanged();
            createBackendClient({ baseUrl: url, adapter: own, accessTokenFactory: () => "t" }).sessionChanged();
            print("told", told);

            const without: HttpAdapter = { request: () => Promise.reject(new Error("unused")) };
            print("without", message(() => createBackendClient({ baseUrl: url, adapter: without }).sessionChanged()));
            print("without, token", message(() => createBackendClient({ baseUrl: url, adapter: without, accessTokenFactory: () => "t" }).sessionChanged()));
            print("refused", message(() => createBackendClient({ baseUrl: url, adapter: own, sessionKey: () => "ann" } as never)));
            """);

        const string Missing = "TypeError: The adapter of yours (adapter) has no sessionChanged. Add it: one around another adapter calls that one's, one that repeats no request does nothing.";
        Assert.Equal(
            [
                """unsaid {"status":200,"body":"bob"} Bearer ann,Bearer bob""",
                """said {"status":401} Bearer ann""",
                """key {"status":401} Bearer ann""",
                """own {"status":401} Bearer ann""",
                "told 2",
                $"without {Missing}",
                $"without, token {Missing}",
                "refused TypeError: sessionKey applies to the HTTP adapter SignWeave ships; an adapter of yours (adapter) sets it itself.",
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
