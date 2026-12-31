#pragma warning disable IDE0005
using SignWeave.Core.IR;
using SignWeave.Tests.Shared;
using Xunit;
#pragma warning restore IDE0005

namespace SignWeave.Generators.TypeScript.Tests;

/// <summary>
/// #88: the names of the entry point, and what it does where the backend leaves something open.
/// What it does at run time is <c>Integration/ClientEntryRuntimeTests</c>.
/// </summary>
public sealed class ClientEntryTests
{
    private static Model Model(string project, IReadOnlyList<RestResource> rest, IReadOnlyList<HubContract> hubs) => new()
    {
        Header = new ModelHeader { GeneratorVersion = "0.1.0-test", SourceProjectName = project },
        Types = [],
        Rest = rest,
        Hubs = hubs,
        Serialization = new SerializationContext
        {
            Rest = new JsonContext { PropertyNaming = NamingConvention.CamelCase, DefaultEnumNaming = NamingConvention.CamelCase },
            SignalR = new JsonContext { PropertyNaming = NamingConvention.CamelCase, DefaultEnumNaming = NamingConvention.CamelCase },
        },
    };

    private static RestResource Resource(string name) => new() { Name = name, RoutePrefix = name.ToLowerInvariant(), Operations = [], Filter = FilterMetadata.Empty };

    private static HubContract Hub(string name, string? path) => new()
    {
        Name = name,
        RoutePath = path,
        ServerMethods = [],
        ReceiverMethods = [],
        Filter = FilterMetadata.Empty,
    };

    private static string Entry(Model model)
        => TypeScriptGenerator.Generate(model, new GeneratorOptions { GeneratorVersion = "0.1.0-test", EmitBanner = false })
            .Single(f => f.RelativePath == "client.ts").Contents;

    [Theory]
    [InlineData("Shop", "createShopClient")]
    [InlineData("My.Shop-Api", "createMyShopApiClient")]
    [InlineData("shop", "createShopClient")]
    [InlineData("1st", "create_1stClient")]
    public void The_Entry_Point_Is_Named_After_The_Backend_Project(string project, string factory)
        => Assert.Contains($"export function {factory}(", Entry(Model(project, [Resource("Orders")], [])), StringComparison.Ordinal);

    [Fact]
    public void A_Controller_Named_Like_The_Project_Moves_The_Entry_Point_Aside()
    {
        // createOrdersClient is the controller's, and composables/useOrdersClient.ts its composable.
        var entry = Entry(Model("Orders", [Resource("Orders")], [Hub("Orders", "/hubs/orders")]));

        Assert.Contains("export function createOrdersApiClient(options: OrdersApiClientOptions): OrdersApiClient;", entry, StringComparison.Ordinal);
        Assert.Contains("orders: restClients.createOrdersClient(adapter),", entry, StringComparison.Ordinal);

        // createChatHubClient is the hub's.
        Assert.Contains("export function createChatHubApiClient(", Entry(Model("ChatHub", [], [Hub("Chat", "/hubs/chat")])), StringComparison.Ordinal);
    }

    [Fact]
    public void A_Hub_Whose_Path_Could_Not_Be_Read_Has_None_And_Says_So_When_It_Is_Used()
    {
        var entry = Entry(Model("Shop", [], [Hub("Live", null), Hub("Feed", "/rt/feed")]));

        Assert.Contains("return hub(\"live\", undefined, hubClients.createLiveHubClient);", entry, StringComparison.Ordinal);
        Assert.Contains("return hub(\"feed\", \"/rt/feed\", hubClients.createFeedHubClient);", entry, StringComparison.Ordinal);
        Assert.Contains("could not be read from the backend's MapHub call (warning SW3007): set hubs.${name}.path or hubs.${name}.url in the options.", entry, StringComparison.Ordinal);
    }

    [Fact]
    public void Without_Hubs_The_Entry_Point_Imports_No_SignalR_And_Without_Rest_No_Http_Runtime()
    {
        var restOnly = Entry(Model("Shop", [Resource("Orders")], []));
        var hubsOnly = Entry(Model("Shop", [], [Hub("Live", "/hubs/live")]));

        Assert.DoesNotContain("@microsoft/signalr", restOnly, StringComparison.Ordinal);
        Assert.DoesNotContain("hub-client", restOnly, StringComparison.Ordinal);
        Assert.DoesNotContain("readonly hubs:", restOnly, StringComparison.Ordinal);
        Assert.DoesNotContain("runtime/", hubsOnly, StringComparison.Ordinal);
        Assert.DoesNotContain("rest-client", hubsOnly, StringComparison.Ordinal);
    }

    [Fact]
    public void A_Model_Without_Rest_And_Hubs_Has_No_Entry_Point()
        => Assert.DoesNotContain(
            TypeScriptGenerator.Generate(Model("Shop", [], []), new GeneratorOptions { GeneratorVersion = "0.1.0-test" }),
            f => f.RelativePath == "client.ts");

    [TypeScriptFact]
    public void Every_Variant_Type_Checks()
        => TypeScriptCheck.AssertTypeChecks(
            new[]
            {
                ("both", Model("Shop", [Resource("Orders"), Resource("Delete")], [Hub("Live", null), Hub("Class", "/hubs/class")])),
                ("rest", Model("Shop", [Resource("Orders")], [])),
                ("hubs", Model("Shop", [], [Hub("Live", "/hubs/live")])),
            }.SelectMany(variant => TypeScriptGenerator.Generate(variant.Item2, new GeneratorOptions { GeneratorVersion = "0.1.0-test" })
                .Select(f => (variant.Item1 + "/" + f.RelativePath, f.Contents))),
            // A resource without operations and a hub without methods leave their factory's parameter unused.
            """{ "noUnusedParameters": false }""");

    /// <summary>
    /// #360: next to an adapter of one's own, baseUrl may be left out, by an overload placed
    /// first; the options type and the last overload, which Parameters reads, stay as they were.
    /// A model without REST has no adapter, and keeps baseUrl required.
    /// </summary>
    [TypeScriptFact]
    public void BaseUrl_May_Be_Left_Out_Next_To_An_Adapter_Of_Ones_Own()
    {
        const string Common = """
            import { createShopClient, type ShopClientOptions } from "./client";
            import type { HttpAdapter } from "./runtime/http-adapter";

            type Equal<A, B> = (<T>() => T extends A ? 1 : 2) extends (<T>() => T extends B ? 1 : 2) ? true : false;
            function assert<T extends true>(): T | void {}

            declare const adapter: HttpAdapter;
            declare const maybe: HttpAdapter | undefined;

            export function overloads(): void {
                void createShopClient({ adapter });
                void createShopClient({ adapter, accessTokenFactory: () => "t" });
                void createShopClient({ baseUrl: "", adapter });
                // @ts-expect-error an adapter that may be undefined is no adapter of one's own: baseUrl is required
                void createShopClient({ adapter: maybe });
                // @ts-expect-error baseUrl or an adapter
                void createShopClient({});
                // @ts-expect-error headers are the shipped adapter's, which needs baseUrl
                void createShopClient({ adapter, headers: () => ({}) });
                // @ts-expect-error so is fetch
                void createShopClient({ adapter, fetch: async () => new Response() });
                // @ts-expect-error so is onUnauthorized
                void createShopClient({ adapter, onUnauthorized: () => false });
                // @ts-expect-error so is onResponse
                void createShopClient({ adapter, onResponse: () => undefined });
                // @ts-expect-error so is shouldRefresh
                void createShopClient({ adapter, shouldRefresh: () => false });
                // @ts-expect-error so is sessionKey
                void createShopClient({ adapter, sessionKey: () => "ann" });
                const options: ShopClientOptions = { baseUrl: "" };
                void createShopClient(options);
                assert<Equal<Parameters<typeof createShopClient>[0], ShopClientOptions>>();
                assert<Equal<ShopClientOptions["baseUrl"], string>>();
            }

            """;
        const string Hubs = """
            export function hubs(): void {
                void createShopClient({ adapter, hubs: { live: { url: "https://hubs.example/live" } } });
            }

            """;
        const string HubsOnly = """
            import { createShopClient } from "./client";

            export function hubsOnly(): void {
                void createShopClient({ baseUrl: "" });
                // @ts-expect-error a model without REST has no adapter: baseUrl stays required
                void createShopClient({});
            }

            """;
        TypeScriptCheck.AssertTypeChecks(
            new[]
            {
                ("both", Model("Shop", [Resource("Orders")], [Hub("Live", "/hubs/live")]), Common + Hubs),
                ("rest", Model("Shop", [Resource("Orders")], []), Common),
                ("hubs", Model("Shop", [], [Hub("Live", "/hubs/live")]), HubsOnly),
            }.SelectMany(variant => TypeScriptGenerator.Generate(variant.Item2, new GeneratorOptions { GeneratorVersion = "0.1.0-test" })
                .Select(f => (variant.Item1 + "/" + f.RelativePath, f.Contents))
                .Append((variant.Item1 + "/types.ts", variant.Item3))),
            """{ "noUnusedParameters": false }""");
    }

    /// <summary>
    /// #362: the arms take the handled mark (true or absent), onUnauthorized may return
    /// "handled", and the entry point exports isHandled, handled and ResponseContext. handled works
    /// in every form of a hook, async ones whose only result it is included. #369: so may onResponse.
    /// </summary>
    [TypeScriptFact]
    public void Arms_And_Hooks_Take_The_Handled_Mark()
    {
        const string Types = """
            import { createShopClient, handled, isHandled, type ApiResponse, type ApiResponseNoBody, type ResponseContext, type UnexpectedResponse } from "./client";
            import { createHttpAdapter, type ResponseContext as RuntimeResponseContext } from "./runtime/http-client";
            import { handled as runtimeHandled, handledArm, markHandled, type HttpAdapter, type HttpResponse } from "./runtime/http-adapter";

            type Equal<A, B> = (<T>() => T extends A ? 1 : 2) extends (<T>() => T extends B ? 1 : 2) ? true : false;
            function assert<T extends true>(): T | void {}

            export function arms(response: HttpResponse): void {
                const ok: ApiResponse<200, string> = { status: 200, body: "x", handled: true };
                const denied: ApiResponseNoBody<401> = { status: 401, handled: true };
                const unexpected: UnexpectedResponse = { status: 500, body: "", unexpected: true, handled: true };
                // @ts-expect-error the mark is true or absent
                const wrong: ApiResponseNoBody<401> = { status: 401, handled: false };
                assert<Equal<ApiResponseNoBody<401>["handled"], true | undefined>>();
                // handledArm keeps the arm's type.
                assert<Equal<ReturnType<typeof handledArm<ApiResponseNoBody<401>>>, ApiResponseNoBody<401>>>();
                const marked: HttpResponse = markHandled(response);
                void [ok, denied, unexpected, wrong, marked, isHandled(denied), isHandled(undefined)];
            }

            declare const adapter: HttpAdapter;
            declare function signOut(): Promise<void>;

            export function exports(): void {
                assert<Equal<ResponseContext, RuntimeResponseContext>>();
                assert<Equal<typeof handled, "handled">>();
                void (handled === runtimeHandled);
            }

            // return handled, in every form of the hook: sync, async, its only result or one of several.
            export function handledInEveryForm(): void {
                void createHttpAdapter({ baseUrl: "", onUnauthorized: () => handled });
                void createHttpAdapter({ baseUrl: "", onUnauthorized: async () => handled });
                void createHttpAdapter({ baseUrl: "", onUnauthorized: async () => { await signOut(); return handled; } });
                void createHttpAdapter({ baseUrl: "", onUnauthorized: ({ operation }) => (operation.anonymous ? false : handled) });
                // Through the overloads of the entry point.
                void createShopClient({ baseUrl: "", onUnauthorized: () => handled });
                void createShopClient({ baseUrl: "", onUnauthorized: async () => handled });
                void createShopClient({ baseUrl: "", onUnauthorized: async () => { await signOut(); return handled; } });
                void createShopClient({ baseUrl: "", onUnauthorized: async ({ operation }) => (operation.anonymous ? false : handled) });
                // A hook typed on its own, with the entry point's ResponseContext.
                const own = async (context: ResponseContext) => (context.operation.anonymous ? false : handled);
                void createShopClient({ baseUrl: "", onUnauthorized: own });
                // Next to an adapter of one's own (#360) it is refused, handled or not.
                // @ts-expect-error onUnauthorized is the shipped adapter's
                void createShopClient({ adapter, onUnauthorized: async () => handled });
            }

            export function hooks(): void {
                void createHttpAdapter({ baseUrl: "", onUnauthorized: () => "handled" });
                void createHttpAdapter({ baseUrl: "", onUnauthorized: async () => true });
                void createShopClient({ baseUrl: "", onUnauthorized: (context: ResponseContext) => (context.operation.anonymous ? false : "handled") });
                // Through the overloads of the entry point too, also without a parameter.
                void createShopClient({ baseUrl: "", onUnauthorized: () => "handled" });
                void createShopClient({ baseUrl: "", onUnauthorized: () => { return "handled"; } });
                void createShopClient({ baseUrl: "", onUnauthorized: async ({ operation }) => (operation.anonymous ? false : "handled") });
                // An async function whose only result is "handled" says it as const: TypeScript
                // reads Promise<string> otherwise.
                void createShopClient({ baseUrl: "", onUnauthorized: async () => "handled" as const });
                // @ts-expect-error true, false or "handled"
                void createHttpAdapter({ baseUrl: "", onUnauthorized: () => "done" });
            }

            // #369: onResponse returns nothing or "handled", also as a promise.
            export function onResponse(): void {
                void createHttpAdapter({ baseUrl: "", onResponse: async () => {} });
                void createHttpAdapter({ baseUrl: "", onResponse: () => {} });
                void createHttpAdapter({ baseUrl: "", onResponse: ({ response }) => (response.status === 409 ? "handled" : undefined) });
                void createShopClient({ baseUrl: "", onResponse: async (context: ResponseContext) => (isHandled(context.response) ? undefined : "handled") });
                // Through the overloads of the entry point, also without a parameter.
                void createShopClient({ baseUrl: "", onResponse: () => "handled" });
                void createShopClient({ baseUrl: "", onResponse: async () => "handled" as const });
                // @ts-expect-error nothing or "handled": there is no repetition here
                void createHttpAdapter({ baseUrl: "", onResponse: () => true });
            }

            // #369: return handled, in every form of onResponse.
            export function onResponseHandled(): void {
                void createHttpAdapter({ baseUrl: "", onResponse: () => handled });
                void createHttpAdapter({ baseUrl: "", onResponse: async () => handled });
                void createHttpAdapter({ baseUrl: "", onResponse: async () => { await signOut(); return handled; } });
                void createHttpAdapter({ baseUrl: "", onResponse: async ({ response }) => { if (response.status !== 409) return; return handled; } });
                void createHttpAdapter({ baseUrl: "", onResponse: ({ response }) => (response.status === 409 ? handled : undefined) });
                // Through the overloads of the entry point.
                void createShopClient({ baseUrl: "", onResponse: () => handled });
                void createShopClient({ baseUrl: "", onResponse: async () => handled });
                void createShopClient({ baseUrl: "", onResponse: async () => { await signOut(); return handled; } });
                void createShopClient({ baseUrl: "", onResponse: async ({ response }) => { if (response.status !== 409) return; return handled; } });
                void createShopClient({ baseUrl: "", onUnauthorized: async () => handled, onResponse: async () => handled });
                // Next to an adapter of one's own (#360) it is refused, handled or not.
                // @ts-expect-error onResponse is the shipped adapter's
                void createShopClient({ adapter, onResponse: async () => handled });
            }

            """;
        TypeScriptCheck.AssertTypeChecks(
            TypeScriptGenerator.Generate(Model("Shop", [Resource("Orders")], []), new GeneratorOptions { GeneratorVersion = "0.1.0-test" })
                .Select(f => (f.RelativePath, f.Contents))
                .Append(("types.ts", Types)),
            """{ "noUnusedParameters": false }""");
    }

    /// <summary>
    /// #402: the option fetch is what the adapter calls, <c>(url: string, init: RequestInit) =&gt;
    /// Promise&lt;Response&gt;</c>: the platform's own fits, and so does a mock that takes a string,
    /// which is no <c>typeof fetch</c>. The forms without a parameter keep the type of their
    /// result through the two overloads of the entry point.
    /// </summary>
    [TypeScriptTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_Ways_To_Write_Fetch_Type_Check(bool exactOptionalPropertyTypes)
    {
        const string Types = """
            import { createShopClient, type ShopClientOptions } from "./client";
            import { createHttpAdapter, type HttpAdapterOptions } from "./runtime/http-client";

            const mock = async (url: string, init: RequestInit): Promise<Response> => new Response(`${init.method} ${url}`);
            // @ts-expect-error why the option is not typeof fetch: a mock that takes a string is none
            export const notTheGlobal: typeof fetch = mock;
            export const option: HttpAdapterOptions["fetch"] = mock;
            export const forwarded: ShopClientOptions["fetch"] = option;

            export function ways(): void {
                void createHttpAdapter({ baseUrl: "", fetch });
                void createHttpAdapter({ baseUrl: "", fetch: mock });
                void createHttpAdapter({ baseUrl: "", fetch: (url, init) => fetch(url, { ...init, keepalive: true }) });
                // @ts-expect-error a promise of a Response
                void createHttpAdapter({ baseUrl: "", fetch: () => new Response() });

                // Through the overloads of the entry point.
                void createShopClient({ baseUrl: "", fetch });
                void createShopClient({ baseUrl: "", fetch: mock });
                void createShopClient({ baseUrl: "", fetch: (url, init) => fetch(url, { ...init, keepalive: true }) });
                void createShopClient({ baseUrl: "", fetch: async () => new Response() });
                void createShopClient({ baseUrl: "", fetch: () => new Promise((resolve) => setTimeout(() => resolve(new Response()), 5)) });
                // @ts-expect-error a promise of a Response
                void createShopClient({ baseUrl: "", fetch: async () => "ok" });
            }

            """;
        TypeScriptCheck.AssertTypeChecks(
            TypeScriptGenerator.Generate(Model("Shop", [Resource("Orders")], []), new GeneratorOptions { GeneratorVersion = "0.1.0-test" })
                .Select(f => (f.RelativePath, f.Contents))
                .Append(("types.ts", Types)),
            $$"""{ "noUnusedParameters": false, "exactOptionalPropertyTypes": {{(exactOptionalPropertyTypes ? "true" : "false")}} }""");
    }

    /// <summary>
    /// #432: sessionKey gives a value that can be compared, not a promise or an object, which is
    /// another one at every call; the shipped adapter always has sessionChanged, another one may.
    /// </summary>
    [TypeScriptFact]
    public void SessionKey_Is_A_Synchronous_Value_And_The_Shipped_Adapter_Has_SessionChanged()
    {
        const string Types = """
            import { createShopClient, type ShopClient, type ShopClientOptions } from "./client";
            import type { HttpAdapter } from "./runtime/http-adapter";
            import { createHttpAdapter, type HttpAdapterOptions } from "./runtime/http-client";

            declare const store: { sessionId?: string; user: { id: number } | null };

            export const option: HttpAdapterOptions["sessionKey"] = () => store.sessionId;
            export const forwarded: ShopClientOptions["sessionKey"] = option;

            export function ways(client: ShopClient): void {
                void createHttpAdapter({ baseUrl: "", sessionKey: () => store.sessionId });
                void createHttpAdapter({ baseUrl: "", sessionKey: () => store.user?.id ?? null });
                void createShopClient({ baseUrl: "", sessionKey: () => store.sessionId });
                void createShopClient({ baseUrl: "", sessionKey: () => store.user?.id });
                // @ts-expect-error a value, not a promise of one: every promise is another one
                void createHttpAdapter({ baseUrl: "", sessionKey: async () => "ann" });
                // @ts-expect-error nor an object
                void createHttpAdapter({ baseUrl: "", sessionKey: () => ({ user: "ann" }) });
                // @ts-expect-error through the entry point as well
                void createShopClient({ baseUrl: "", sessionKey: async () => "ann" });

                createHttpAdapter({ baseUrl: "" }).sessionChanged();
                client.sessionChanged();
                const shipped: HttpAdapter = createHttpAdapter({ baseUrl: "" });
                // @ts-expect-error an adapter of one's own may have none
                shipped.sessionChanged();
                const own: HttpAdapter = { request: (input) => shipped.request(input), sessionChanged: () => shipped.sessionChanged?.() };
                void createShopClient({ adapter: own });
            }

            """;
        TypeScriptCheck.AssertTypeChecks(
            TypeScriptGenerator.Generate(Model("Shop", [Resource("Orders")], []), new GeneratorOptions { GeneratorVersion = "0.1.0-test" })
                .Select(f => (f.RelativePath, f.Contents))
                .Append(("types.ts", Types)),
            """{ "noUnusedParameters": false }""");
    }

    /// <summary>
    /// #401: shouldRefresh is synchronous and gets the context of the hooks; <c>repeated</c> in
    /// that context is <c>true</c> or absent, so a context written by hand needs none.
    /// </summary>
    [TypeScriptFact]
    public void ShouldRefresh_Is_Synchronous_And_Repeated_Is_True_Or_Absent()
    {
        const string Types = """
            import { createShopClient, type ResponseContext, type ShopClientOptions } from "./client";
            import { createHttpAdapter, type HttpAdapterOptions } from "./runtime/http-client";

            type Equal<A, B> = (<T>() => T extends A ? 1 : 2) extends (<T>() => T extends B ? 1 : 2) ? true : false;
            function assert<T extends true>(): T | void {}

            const own = (context: ResponseContext): boolean => context.operation.action !== "logoutAll";
            export const option: HttpAdapterOptions["shouldRefresh"] = own;
            export const forwarded: ShopClientOptions["shouldRefresh"] = option;

            export function ways(): void {
                void createHttpAdapter({ baseUrl: "", shouldRefresh: own });
                void createHttpAdapter({ baseUrl: "", shouldRefresh: () => false });
                void createHttpAdapter({ baseUrl: "", shouldRefresh: ({ operation }) => operation.action !== "logoutAll" });
                void createShopClient({ baseUrl: "", shouldRefresh: own, onUnauthorized: () => true });
                void createShopClient({ baseUrl: "", shouldRefresh: () => false });
                void createShopClient({ baseUrl: "", shouldRefresh: ({ operation }) => operation.action !== "logoutAll" });
                // @ts-expect-error a boolean, not a promise of one: every promise would count as true
                void createHttpAdapter({ baseUrl: "", shouldRefresh: async () => false });
                // @ts-expect-error through the entry point as well
                void createShopClient({ baseUrl: "", shouldRefresh: async () => false });
            }

            export function repeated({ request, response, operation }: ResponseContext): ResponseContext {
                assert<Equal<ResponseContext["repeated"], true | undefined>>();
                void createHttpAdapter({ baseUrl: "", onResponse: (context) => { if (context.repeated) return; } });
                return { request, response, operation };
            }

            """;
        TypeScriptCheck.AssertTypeChecks(
            TypeScriptGenerator.Generate(Model("Shop", [Resource("Orders")], []), new GeneratorOptions { GeneratorVersion = "0.1.0-test" })
                .Select(f => (f.RelativePath, f.Contents))
                .Append(("types.ts", Types)),
            """{ "noUnusedParameters": false }""");
    }
}
