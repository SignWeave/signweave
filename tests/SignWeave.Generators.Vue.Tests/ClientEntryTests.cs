using SignWeave.Roslyn.Extraction;
using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;
using Xunit;

namespace SignWeave.Generators.Vue.Tests;

/// <summary>
/// #88: the entry point's provide/inject, run in Node against a hosted backend
/// (<see cref="HubBackends.Entry"/>): the plugin, <c>provideBackendClient</c> in a component, the
/// composables that take the provided client when they are called without an adapter or a URL,
/// one shared connection for every hub composable that stays when a scope ends, and the
/// composables with an adapter or a URL of their own as before.
/// </summary>
public sealed class ClientEntryTests
{
    private const string Script = """
        import { createApp, createRenderer, defineComponent, effectScope, h, toRaw } from "vue";
        import { LogLevel } from "@microsoft/signalr";
        import { createBackendClient, type BackendClient } from "./client";
        import { createHttpAdapter } from "./runtime/http-client";
        import { BackendClientPlugin, ok, provideBackendClient, useBackendClient } from "./composables/useBackendClient";
        import { useMeClient } from "./composables/useMeClient";
        import { useStatsClient } from "./composables/useStatsClient";
        import { useSecureHub } from "./composables/useSecureHub";

        const url = "__URL__";
        function print(...values: unknown[]): void {
            console.log(values.map(v => typeof v === "string" ? v : JSON.stringify(v)).join(" "));
        }
        function message(action: () => unknown): string {
            try {
                action();
                return "no error";
            } catch (e) {
                return e instanceof Error ? e.message : String(e);
            }
        }
        // Waits for a connection on a loaded machine too (#303), and fails instead of going on without it.
        async function until(condition: () => boolean): Promise<void> {
            for (const end = Date.now() + 30_000; !condition();) {
                if (Date.now() > end) throw new Error("until: gave up after 30 s on " + condition.toString());
                await new Promise(resolve => setTimeout(resolve, 10));
            }
        }

        let token = "ann";
        const client = createBackendClient({ baseUrl: url, accessTokenFactory: () => token, configureHubs: b => { b.configureLogging(LogLevel.None); } });
        const own = effectScope();

        async function main(): Promise<void> {

            print("outside setup", message(() => useBackendClient()));
            print("none provided", message(() => createApp({}).runWithContext(() => useBackendClient())));
            print("hub without a client", message(() => createApp({}).runWithContext(() => useSecureHub())));

            const app = createApp({});
            app.use(BackendClientPlugin, client);
            const scope = effectScope();
            const used = app.runWithContext(() => scope.run(() => ({
                root: useBackendClient(),
                me: useMeClient(),
                stats: useStatsClient(),
                first: useSecureHub(),
                second: useSecureHub({ autoConnect: false }),
            })))!;
            print("provided", used.root === client, toRaw(used.me.client.value) === client.rest.me);

            await until(() => used.second.state.value === "Connected");
            print("shared", used.first.state.value, used.second.state.value, await used.second.client.value!.who(), await ok(used.stats.client.value.connections()));
            print("rest", await used.me.client.value.get());

            const other = effectScope();
            app.runWithContext(() => other.run(() => useSecureHub()));
            other.stop();
            await new Promise(resolve => setTimeout(resolve, 50));
            print("a scope ends", client.hubs.secure.state, used.first.client.value !== null);

            token = "bob";
            await client.hubs.secure.restart();
            await until(() => used.first.state.value === "Connected");
            print("restarted", used.first.state.value, await used.first.client.value!.who(), await ok(client.rest.stats.connections()));

            await used.second.stop();
            print("stopped", used.first.state.value, used.first.client.value === null, used.first.error.value === null);
            scope.stop();

            const mine = own.run(() => ({
                hub: useSecureHub({ url: url + "/live/secure", accessTokenFactory: () => "cyd", autoConnect: false }),
                me: useMeClient({ adapter: createHttpAdapter({ baseUrl: url, headers: () => ({ Authorization: "Bearer dan" }) }) }),
            }))!;
            await mine.hub.start();
            print("own", await mine.hub.client.value!.who(), await mine.me.client.value.get(), await ok(client.rest.stats.connections()));
            own.stop();

            let seen: BackendClient | undefined;
            const Child = defineComponent({ setup() { seen = useBackendClient(); return () => null; } });
            const Parent = defineComponent({ setup() { provideBackendClient(client); return () => h(Child); } });
            const renderer = createRenderer<object, object>({
                patchProp() {}, insert() {}, remove() {}, setText() {}, setElementText() {},
                createElement: () => ({}), createText: () => ({}), createComment: () => ({}),
                parentNode: () => null, nextSibling: () => null,
            });
            renderer.createApp(Parent).mount({});
            print("provided by a component", seen === client);
        }

        // Whatever failed, the connections close, so that Node exits and the output shows the failure (#303).
        main()
            .catch((e: unknown) => print("failed:", e instanceof Error ? e.message : e))
            .finally(async () => {
                own.stop();
                await client.stop();
            });
        """;

    private static IReadOnlyList<SignWeave.Generators.TypeScript.EmittedFile> Generate()
    {
        var extraction = SymbolExtractor.ExtractFromCompilation(InlineBackend.Compile(HubBackends.Entry), new ExtractionOptions
        {
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Backend",
            Target = "vue",
            Config = TestConfig.WithoutValidationArm(null),
        });
        return VueGenerator.Generate(extraction.Model, new GeneratorOptions { GeneratorVersion = "0.1.0-test", EmitBanner = false });
    }

    /// <summary>
    /// The two modes are two shapes: what compiled before the entry point compiles and means what
    /// it meant, and an option that only a connection or a client of its own takes is refused
    /// without the URL or the adapter, instead of being dropped for the shared one.
    /// </summary>
    private const string Shapes = """
        import { createHttpAdapter } from "./runtime/http-client";
        import { useSecureHub } from "./composables/useSecureHub";
        import { useMeClient, type UseMeClientOptions } from "./composables/useMeClient";
        import type { MeClientWithUrls } from "./rest-client";
        import type { Ref } from "vue";
        import { createBackendClient } from "./client";

        declare const maybeUrl: string | undefined;
        declare const optionsList: UseMeClientOptions[];
        declare const maybeAdapter: ReturnType<typeof createHttpAdapter> | undefined;
        const token = () => "t";

        // #357: headers gets the request, at the entry point and in an adapter of a client of its own; one without the parameter still compiles.
        export const csrf = createBackendClient({ baseUrl: "", headers: (request) => (request.method === "GET" ? {} : { "X-CSRF-Protection": "1" }) });
        export const plain = createBackendClient({ baseUrl: "", accessTokenFactory: token, headers: () => ({ "X-Tenant": "a" }) });
        export const ownCsrf = () => useMeClient({ adapter: createHttpAdapter({ baseUrl: "", headers: async ({ method, operation }) => (method === "GET" || operation.anonymous ? {} : { "X-CSRF-Protection": "1" }) }) });

        export function shapes(): void {
            // What the CLI before the entry point took, as it was.
            const own = useSecureHub({ url: "/hubs/secure", accessTokenFactory: token, autoConnect: false });
            own.client.value?.onNotice(() => undefined);
            // @ts-expect-error a connection of its own has no client before it connects
            own.client.value.onNotice(() => undefined);
            useMeClient({ adapter: createHttpAdapter({ baseUrl: "" }) });

            // The provided client.
            const shared = useSecureHub();
            shared.client.value.onNotice(() => undefined);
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
            useMeClient({ adapter: maybeAdapter });
            // @ts-expect-error options without an adapter
            useMeClient({});

            // #336: why the two overloads stay although unified-signatures reports them. One
            // signature with a rest tuple took the same calls, but broke these, which compile here.
            const optional: (options?: UseMeClientOptions) => { client: Ref<MeClientWithUrls> } = useMeClient;
            const maybe: (options: UseMeClientOptions | undefined) => unknown = useMeClient;
            const mapped = optionsList.map(useMeClient);
            const mock: (...args: Parameters<typeof useMeClient>) => unknown = (given: UseMeClientOptions) => given;
            void [optional, maybe, mapped, mock];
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

    /// <summary>
    /// The entry Composable exports the helpers and the arm types of a result (#292), as client.ts does:
    /// each one is imported from there and used.
    /// </summary>
    private const string EntryExports = """
        import { ApiError, expectStatus, isErrorOf, ok } from "./composables/useBackendClient";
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
        } from "./composables/useBackendClient";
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
    public void The_Entry_Composable_Exports_The_Helpers_And_The_Arms_Of_A_Result()
        => TypeScriptCheck.AssertTypeChecks(Generate().Select(f => (f.RelativePath, f.Contents)).Append(("exports.ts", EntryExports)));

    private const string Subscriptions = """
        import { createApp, createRenderer, defineComponent, effectScope } from "vue";
        import { LogLevel } from "@microsoft/signalr";
        import { createBackendClient } from "./client";
        import { BackendClientPlugin } from "./composables/useBackendClient";
        import { useSecureHub } from "./composables/useSecureHub";

        const url = "__URL__";
        function print(...values: unknown[]): void {
            console.log(values.map(v => typeof v === "string" ? v : JSON.stringify(v)).join(" "));
        }

        async function main(): Promise<void> {
            let token = "ann";
            const client = createBackendClient({ baseUrl: url, accessTokenFactory: () => token, configureHubs: b => { b.configureLogging(LogLevel.None); } });
            const app = createApp({});
            app.use(BackendClientPlugin, client);
            const seen: string[] = [];

            // Before the connection is up: the client is there, and so is the handler afterwards.
            const scopeA = effectScope();
            const a = app.runWithContext(() => scopeA.run(() => useSecureHub({ autoConnect: false })))!;
            print("before connect", a.client.value !== null, a.state.value);
            a.client.value.onNotice(text => seen.push("A" + text));
            await client.hubs.secure.start();

            // After it is up, from a second component.
            const scopeB = effectScope();
            const b = app.runWithContext(() => scopeB.run(() => useSecureHub()))!;
            print("after connect", b.state.value);
            b.client.value.onNotice(text => seen.push("B" + text));
            await b.client.value.echo("1");

            // Across a restart with another token.
            token = "bob";
            await client.hubs.secure.restart();
            await a.client.value.echo("2");

            // The end of a scope removes the handlers registered through its composable only.
            scopeB.stop();
            await a.client.value.echo("3");
            scopeA.stop();
            await client.hubs.secure.client.echo("4");
            print("seen", seen);

            // The plugin stops the hubs when the application is unmounted.
            const renderer = createRenderer<object, object>({
                patchProp() {}, insert() {}, remove() {}, setText() {}, setElementText() {},
                createElement: () => ({}), createText: () => ({}), createComment: () => ({}),
                parentNode: () => null, nextSibling: () => null,
            });
            const mounted = renderer.createApp(defineComponent({ render: () => null })).use(BackendClientPlugin, client);
            mounted.mount({});
            mounted.unmount();
            await new Promise(resolve => setTimeout(resolve, 100));
            print("unmounted", client.hubs.secure.state);
        }

        main().catch((e: unknown) => print("failed:", e instanceof Error ? e.message : e));
        """;

    [TypeScriptFact]
    public async Task Handlers_Registered_Through_A_Composable_Live_As_Long_As_Its_Scope_Across_Restarts()
    {
        var files = Generate();
        await using var backend = await InlineBackend.HostAsync(HubBackends.Entry, listen: true);

        var output = await Task.Run(() => TypeScriptCheck.Run(
            [.. files.Select(f => (f.RelativePath, f.Contents)), ("main.ts", Subscriptions.Replace("__URL__", backend.BaseUrl, StringComparison.Ordinal))],
            "main.ts"));

        Assert.Equal(
            string.Join("\n", "before connect true Disconnected", "after connect Connected", """seen ["A1","B1","A2","B2","A3"]""", "unmounted Disconnected"),
            string.Join("\n", output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(l => !l.StartsWith('['))));
    }

    [TypeScriptFact]
    public async Task The_Composables_Take_The_Provided_Client_And_Share_Its_Hub_Connection()
    {
        var files = Generate();
        await using var backend = await InlineBackend.HostAsync(HubBackends.Entry, listen: true);

        var output = await Task.Run(() => TypeScriptCheck.Run(
            [.. files.Select(f => (f.RelativePath, f.Contents)), ("main.ts", Script.Replace("__URL__", backend.BaseUrl, StringComparison.Ordinal))],
            "main.ts"));

        string[] expected =
            [
                "outside setup useBackendClient() can only be called in a component's setup() or inside app.runWithContext().",
                "none provided useBackendClient() found no BackendClient: install one with app.use(BackendClientPlugin, createBackendClient({ baseUrl })), or call provideBackendClient(client) in the setup() of a parent component.",
                "hub without a client useSecureHub() found no BackendClient: install one with app.use(BackendClientPlugin, createBackendClient({ baseUrl })), or call provideBackendClient(client) in the setup() of a parent component.",
                "provided true true",
                "shared Connected Connected ann 1",
                """rest {"status":200,"body":"ann"}""",
                "a scope ends Connected true",
                "restarted Connected bob 2",
                "stopped Disconnected false true",
                """own cyd {"status":200,"body":"dan"} 3""",
                "provided by a component true",
            ];
        // Vue's and SignalR's own messages start with "[".
        Assert.Equal(
            string.Join("\n", expected),
            string.Join("\n", output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(l => !l.StartsWith('['))));
    }
}
