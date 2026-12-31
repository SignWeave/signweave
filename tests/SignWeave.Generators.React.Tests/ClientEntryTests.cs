using SignWeave.Roslyn.Extraction;
using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;
using Xunit;

namespace SignWeave.Generators.React.Tests;

/// <summary>
/// #88: the entry point's context, rendered with <c>react-test-renderer</c> in Node against a
/// hosted backend (<see cref="HubBackends.Entry"/>): the provider, the hooks that take the
/// provided client when they are called without an adapter or a URL, one shared connection for
/// every hub hook that stays when a component unmounts, and the hooks with an adapter or a URL of
/// their own, without a provider, as before.
/// </summary>
public sealed class ClientEntryTests
{
    private const string Script = """
        import { createElement, act } from "react";
        import TestRenderer from "react-test-renderer";
        import { LogLevel } from "@microsoft/signalr";
        import { createBackendClient, type BackendClient } from "./client";
        import type { MeClient } from "./rest-client";
        import { createHttpAdapter } from "./runtime/http-client";
        import { BackendClientProvider, ok, useBackendClient } from "./hooks/useBackendClient";
        import { useMeClient } from "./hooks/useMeClient";
        import { useSecureHub } from "./hooks/useSecureHub";

        (globalThis as { IS_REACT_ACT_ENVIRONMENT?: boolean }).IS_REACT_ACT_ENVIRONMENT = true;

        const url = "__URL__";
        function print(...values: unknown[]): void {
            console.log(values.map(v => typeof v === "string" ? v : JSON.stringify(v)).join(" "));
        }
        // Waits for a connection on a loaded machine too (#303), and fails instead of going on without it.
        async function settle(until: () => boolean): Promise<void> {
            for (const end = Date.now() + 30_000; !until();) {
                if (Date.now() > end) throw new Error("settle: gave up after 30 s on " + until.toString());
                await act(async () => { await new Promise(resolve => setTimeout(resolve, 20)); });
            }
        }

        type Hub = ReturnType<typeof useSecureHub>;
        const seen: { root?: BackendClient; me?: MeClient; first?: Hub; second?: Hub; own?: Hub; ownMe?: MeClient; outside?: string; hubOutside?: string } = {};
        function must<T>(value: T | null | undefined): T {
            if (value === undefined || value === null) throw new Error("not rendered");
            return value;
        }
        function First() {
            seen.root = useBackendClient();
            seen.me = useMeClient();
            seen.first = useSecureHub();
            return null;
        }
        function Second(props: { autoConnect: boolean }) {
            seen.second = useSecureHub({ autoConnect: props.autoConnect });
            return null;
        }
        function Outside() {
            try { useBackendClient(); seen.outside = "no error"; } catch (e) { seen.outside = (e as Error).message; }
            try { useSecureHub(); seen.hubOutside = "no error"; } catch (e) { seen.hubOutside = (e as Error).message; }
            return null;
        }
        function Own() {
            seen.own = useSecureHub({ url: url + "/live/secure", accessTokenFactory: () => "cyd" });
            seen.ownMe = useMeClient(adapter);
            return null;
        }
        const adapter = createHttpAdapter({ baseUrl: url, headers: () => ({ Authorization: "Bearer dan" }) });

        let token = "ann";
        const client = createBackendClient({ baseUrl: url, accessTokenFactory: () => token, configureHubs: b => { b.configureLogging(LogLevel.None); } });
        let renderer: TestRenderer.ReactTestRenderer | undefined;

        async function main(): Promise<void> {
            await act(async () => { renderer = TestRenderer.create(createElement(Outside)); });
            await act(async () => { renderer!.unmount(); });
            print("outside", seen.outside);
            print("hub outside", seen.hubOutside);

            await act(async () => {
                renderer = TestRenderer.create(createElement(BackendClientProvider, { client }, createElement(First), createElement(Second, { autoConnect: false })));
            });
            await settle(() => must(seen.second).state === "Connected");
            print("provided", seen.root === client, seen.me === client.rest.me);
            print("shared", must(seen.first).state, must(seen.second).state, await must(must(seen.second).client).who(), await ok(client.rest.stats.connections()));
            print("rest", await must(seen.me).get());

            await act(async () => { renderer!.update(createElement(BackendClientProvider, { client }, createElement(First))); });
            await new Promise(resolve => setTimeout(resolve, 50));
            print("a component unmounts", client.hubs.secure.state);

            token = "bob";
            await act(async () => { await client.hubs.secure.restart(); });
            await settle(() => must(seen.first).state === "Connected");
            print("restarted", must(seen.first).state, await must(must(seen.first).client).who(), await ok(client.rest.stats.connections()));

            await act(async () => { await must(seen.first).stop(); });
            await settle(() => must(seen.first).state === "Disconnected");
            print("stopped", must(seen.first).state, must(seen.first).client === null, must(seen.first).error === null);
            await act(async () => { renderer!.unmount(); });

            await act(async () => { renderer = TestRenderer.create(createElement(Own)); });
            await settle(() => must(seen.own).client !== null);
            print("own", await must(must(seen.own).client).who(), await must(seen.ownMe).get(), await ok(client.rest.stats.connections()));
        }

        // Whatever failed, the connections close, so that Node exits and the output shows the failure (#303).
        main()
            .catch((e: unknown) => print("failed:", e instanceof Error ? e.message : e))
            .finally(async () => {
                await act(async () => { renderer?.unmount(); });
                await client.stop();
            });
        """;

    private static IReadOnlyList<SignWeave.Generators.TypeScript.EmittedFile> Generate()
    {
        var extraction = SymbolExtractor.ExtractFromCompilation(InlineBackend.Compile(HubBackends.Entry), new ExtractionOptions
        {
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Backend",
            Target = "react",
            Config = TestConfig.WithoutValidationArm(null),
        });
        return ReactGenerator.Generate(extraction.Model, new GeneratorOptions { GeneratorVersion = "0.1.0-test", EmitBanner = false });
    }

    /// <summary>The two modes are two shapes; what compiled before the entry point compiles and means what it meant.</summary>
    private const string Shapes = """
        import { createHttpAdapter } from "./runtime/http-client";
        import { useSecureHub } from "./hooks/useSecureHub";
        import { useMeClient } from "./hooks/useMeClient";
        import type { HttpAdapter } from "./runtime/http-adapter";
        import type { MeClientWithUrls } from "./rest-client";
        import { createBackendClient } from "./client";

        declare const maybeUrl: string | undefined;
        declare const maybeAdapter: ReturnType<typeof createHttpAdapter> | undefined;
        const adapter = createHttpAdapter({ baseUrl: "" });
        const token = () => "t";

        // #357: headers gets the request, at the entry point and in an adapter of a client of its own; one without the parameter still compiles.
        export const csrf = createBackendClient({ baseUrl: "", headers: (request) => (request.method === "GET" ? {} : { "X-CSRF-Protection": "1" }) });
        export const plain = createBackendClient({ baseUrl: "", accessTokenFactory: token, headers: () => ({ "X-Tenant": "a" }) });
        export const ownCsrf = () => useMeClient(createHttpAdapter({ baseUrl: "", headers: async ({ method, operation }) => (method === "GET" || operation.anonymous ? {} : { "X-CSRF-Protection": "1" }) }));

        export function Shapes() {
            // What the CLI before the entry point took, as it was.
            const own = useSecureHub({ url: "/hubs/secure", accessTokenFactory: token, autoConnect: false });
            own.client?.onNotice(() => undefined);
            // @ts-expect-error a connection of its own has no client before it connects
            own.client.onNotice(() => undefined);
            useMeClient(adapter);

            // The provided client.
            const shared = useSecureHub();
            shared.client.onNotice(() => undefined);
            useSecureHub({ autoConnect: false });
            useMeClient();

            // @ts-expect-error a token without a url
            useSecureHub({ accessTokenFactory: token });
            const tokenOnly = { accessTokenFactory: token, autoConnect: true };
            // @ts-expect-error a token without a url, not as a literal
            useSecureHub(tokenOnly);
            // @ts-expect-error a url that may be undefined
            useSecureHub({ url: maybeUrl });
            // @ts-expect-error an adapter that may be undefined
            useMeClient(maybeAdapter);

            // #336: why the two overloads stay although unified-signatures reports them. One
            // signature with a rest tuple took the same calls, but broke these, which compile here.
            const optional: (adapter?: HttpAdapter) => MeClientWithUrls = useMeClient;
            const maybe: (adapter: HttpAdapter | undefined) => unknown = useMeClient;
            const mapped = [adapter].map(useMeClient);
            const mock: (...args: Parameters<typeof useMeClient>) => unknown = (given: HttpAdapter) => given;
            void [optional, maybe, mapped, mock];
            return null;
        }
        """;

    [TypeScriptTheory]
    [InlineData(null)]
    [InlineData("""{ "exactOptionalPropertyTypes": false }""")]
    public void The_Shared_And_The_Own_Mode_Are_Two_Shapes(string? compilerOptions)
    {
        var files = Generate().Select(f => (f.RelativePath, f.Contents)).Append(("shapes.ts", Shapes));
        if (compilerOptions is null)
            TypeScriptCheck.AssertTypeChecks(files);
        else
            TypeScriptCheck.AssertTypeChecks(files, compilerOptions);
    }

    private const string Subscriptions = """
        import { createElement, act, useEffect } from "react";
        import TestRenderer from "react-test-renderer";
        import { LogLevel } from "@microsoft/signalr";
        import { createBackendClient } from "./client";
        import { BackendClientProvider } from "./hooks/useBackendClient";
        import { useSecureHub } from "./hooks/useSecureHub";

        (globalThis as { IS_REACT_ACT_ENVIRONMENT?: boolean }).IS_REACT_ACT_ENVIRONMENT = true;

        const url = "__URL__";
        function print(...values: unknown[]): void {
            console.log(values.map(v => typeof v === "string" ? v : JSON.stringify(v)).join(" "));
        }

        const seen: string[] = [];
        const rendered: string[] = [];
        // The documented pattern: a handler in an effect, whose cleanup is the unsubscribe the on… method returns.
        function Consumer(props: { name: string }) {
            const { client } = useSecureHub();
            useEffect(() => client.onNotice(text => seen.push(props.name + text)), [client, props.name]);
            return null;
        }
        function Late() {
            const { state } = useSecureHub();
            rendered.push(state);
            return null;
        }

        let token = "ann";
        const client = createBackendClient({ baseUrl: url, accessTokenFactory: () => token, configureHubs: b => { b.configureLogging(LogLevel.None); } });
        const tree = (...children: ReturnType<typeof createElement>[]) => createElement(BackendClientProvider, { client }, ...children);
        let renderer: TestRenderer.ReactTestRenderer | undefined;

        async function main(): Promise<void> {
            // A is there before the connection is up, B comes after.
            await act(async () => { renderer = TestRenderer.create(tree(createElement(Consumer, { key: "A", name: "A" }))); });
            await act(async () => { await client.hubs.secure.start(); });
            await act(async () => { renderer!.update(tree(createElement(Consumer, { key: "A", name: "A" }), createElement(Consumer, { key: "B", name: "B" }))); });
            await act(async () => { await client.hubs.secure.client.echo("1"); });

            token = "bob";
            await act(async () => { await client.hubs.secure.restart(); });
            await act(async () => { await client.hubs.secure.client.echo("2"); });

            // B unmounts: its handler goes, A's stays.
            await act(async () => { renderer!.update(tree(createElement(Consumer, { key: "A", name: "A" }))); });
            await act(async () => { await client.hubs.secure.client.echo("3"); });
            await act(async () => { renderer!.unmount(); });
            await act(async () => { await client.hubs.secure.client.echo("4"); });
            print("seen", seen);

            // Mounted on a connection that is up, the first render says so.
            await act(async () => { renderer = TestRenderer.create(tree(createElement(Late))); });
            print("first render", rendered[0]);
        }

        // Whatever failed, the connection closes, so that Node exits and the output shows the failure (#303).
        main()
            .catch((e: unknown) => print("failed:", e instanceof Error ? e.message : e))
            .finally(async () => {
                await act(async () => { renderer?.unmount(); });
                await client.stop();
            });
        """;

    [TypeScriptFact]
    public async Task Handlers_Registered_In_An_Effect_Live_As_Long_As_The_Component_Across_Restarts()
    {
        var files = Generate();
        await using var backend = await InlineBackend.HostAsync(HubBackends.Entry, listen: true);

        var output = await Task.Run(() => TypeScriptCheck.Run(
            [.. files.Select(f => (f.RelativePath, f.Contents)), ("main.ts", Subscriptions.Replace("__URL__", backend.BaseUrl, StringComparison.Ordinal))],
            "main.ts"));

        Assert.Equal(
            string.Join("\n", """seen ["A1","B1","A2","B2","A3"]""", "first render Connected"),
            string.Join("\n", output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(l => !l.StartsWith('[') && !l.StartsWith("react-test-renderer is deprecated", StringComparison.Ordinal))));
    }

    [TypeScriptFact]
    public async Task The_Hooks_Take_The_Provided_Client_And_Share_Its_Hub_Connection()
    {
        var files = Generate();
        await using var backend = await InlineBackend.HostAsync(HubBackends.Entry, listen: true);

        var output = await Task.Run(() => TypeScriptCheck.Run(
            [.. files.Select(f => (f.RelativePath, f.Contents)), ("main.ts", Script.Replace("__URL__", backend.BaseUrl, StringComparison.Ordinal))],
            "main.ts"));

        string[] expected =
            [
                "outside useBackendClient() found no BackendClient: render the component inside <BackendClientProvider client={createBackendClient({ baseUrl })}>.",
                "hub outside useSecureHub() found no BackendClient: render the component inside <BackendClientProvider client={createBackendClient({ baseUrl })}>.",
                "provided true true",
                "shared Connected Connected ann 1",
                """rest {"status":200,"body":"ann"}""",
                "a component unmounts Connected",
                "restarted Connected bob 2",
                "stopped Disconnected false true",
                """own cyd {"status":200,"body":"dan"} 3""",
            ];
        // SignalR's messages start with "["; the renderer warns that it is deprecated in React 19, where it still works.
        Assert.Equal(
            string.Join("\n", expected),
            string.Join("\n", output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(l => !l.StartsWith('[') && !l.StartsWith("react-test-renderer is deprecated", StringComparison.Ordinal))));
    }

    /// <summary>
    /// The entry Hook exports the helpers and the arm types of a result (#292), as client.ts does:
    /// each one is imported from there and used.
    /// </summary>
    private const string EntryExports = """
        import { ApiError, expectStatus, isErrorOf, ok } from "./hooks/useBackendClient";
        import type {
            ApiProblem,
            ApiResponse,
            ApiResponseNoBody,
            ApiResponseNullWithoutKind,
            ApiResponseOptionalBody,
            ApiResponseWithKind,
            ApiResponseWithoutKind,
            HttpOperation,
            ResponseOf,
            UnexpectedResponse,
        } from "./hooks/useBackendClient";
        import type { BackendClient } from "./client";

        export type Arms =
            | ApiResponse<200, string>
            | ApiResponseNoBody<204>
            | ApiResponseNullWithoutKind<200>
            | ApiResponseOptionalBody<404, number>
            | ApiResponseWithKind<200, "A", string>
            | ApiResponseWithoutKind<404>
            | UnexpectedResponse;

        export async function use(client: BackendClient): Promise<number> {
            const result: ResponseOf<typeof client.rest.stats.connections> = await client.rest.stats.connections();
            void result;
            try {
                const arm = await expectStatus(client.rest.stats.connections(), 200);
                return arm.body;
            } catch (error) {
                const operation: HttpOperation | undefined = error instanceof ApiError ? error.operation : undefined;
                const problem: ApiProblem | undefined = error instanceof ApiError ? error.problem : undefined;
                void [operation, problem];
                if (isErrorOf<typeof client.rest.stats.connections>(error)) return error.status;
                if (error instanceof ApiError) return error.status;
                return ok(client.rest.stats.connections());
            }
        }
        """;

    [TypeScriptFact]
    public void The_Entry_Hook_Exports_The_Helpers_And_The_Arms_Of_A_Result()
        => TypeScriptCheck.AssertTypeChecks(Generate().Select(f => (f.RelativePath, f.Contents)).Append(("exports.ts", EntryExports)));
}
