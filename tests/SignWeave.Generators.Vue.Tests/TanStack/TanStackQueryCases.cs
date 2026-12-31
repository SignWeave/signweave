namespace SignWeave.Tests.TanStack;

/// <summary>
/// What the tests of the TanStack Query building blocks (#296, ADR 0041) give the vue and react
/// targets: a backend with the shapes that matter and the TypeScript that checks the output. Linked
/// into the React tests as well; <see cref="Framework"/> says which package a script imports.
/// </summary>
internal static class TanStackQueryCases
{
    /// <summary>The framework of a test: its TanStack package, and how a script reads a query's data.</summary>
    /// <param name="Package">The package <c>queries.ts</c> imports.</param>
    /// <param name="AsCore">
    /// What makes the package's <c>QueryClient</c> one that query-core's <c>MutationObserver</c>
    /// takes: vue-query's client is a class of its own with another type.
    /// </param>
    /// <param name="Entry">The framework's entry point of the client, which exports the runtime's helpers too.</param>
    public sealed record Framework(string Package, string AsCore, string Entry)
    {
        public static readonly Framework Vue = new("@tanstack/vue-query", " as never", "./composables/useBackendClient");
        public static readonly Framework React = new("@tanstack/react-query", "", "./hooks/useBackendClient");
    }

    /// <summary>
    /// A backend whose operations have the shapes a query's <c>data</c> depends on, a header
    /// parameter, mutations with several and with no parameters, the names the file has to keep
    /// apart, and operations that get no entry.
    /// </summary>
    public const string Backend = """
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Mvc;
        using SignWeave;

        namespace Backend;

        public record Item(int id, string name);

        // Named like the Variables type of ItemsController.Create.
        public record ItemsCreateVariables(string note);

        public record Filter(string text);

        [ApiController, Route("items")]
        public class ItemsController : ControllerBase
        {
            // One success arm, and a header parameter, which is part of the key.
            [HttpGet("{id}")] public ActionResult<Item> Get(int id, [FromHeader(Name = "X-Tenant")] string? tenant) => new Item(id, tenant ?? "");

            // Optional parameters.
            [HttpGet] public ActionResult<Item[]> List(int? page = null, string? search = null) => new Item[0];

            // Optional values named like members every JavaScript object inherits.
            [HttpGet("inherited")] public ActionResult<Item[]> Inherited(string? constructor = null, string? toString = null) => new Item[0];

            // Two success arms.
            [HttpGet("several")]
            [ProducesResponseType(typeof(Item), 200)]
            [ProducesResponseType(typeof(string), 202)]
            public IActionResult Several() => Ok(new Item(1, ""));

            // No body.
            [HttpGet("empty")]
            [ProducesResponseType(204)]
            public IActionResult Empty() => NoContent();

            // Any 2xx, a body of no declared type.
            [HttpGet("untyped")] public IActionResult Untyped() => Ok(1);

            // A body that may be null.
            [HttpGet("maybe")] public ActionResult<Item?> Maybe() => (Item?)null;

            // A query with a body.
            [HttpPost("search"), ClientQuery] public ActionResult<Item[]> Search(Filter filter) => new Item[0];

            // Mutations.
            [HttpPost] public ActionResult<Item> Create(ItemsCreateVariables body) => new Item(1, body.note);
            [HttpPut("{id}")] public ActionResult<Item> Update(int id, Item item, [FromQuery] bool? notify = null) => item;
            [HttpDelete("{id}")]
            [ProducesResponseType(204)]
            public IActionResult Delete(int id) => NoContent();
            [HttpPost("clear")] public ActionResult<int> Clear() => 0;

            // No entry: a file answer by default, and one classified as a query on purpose.
            [HttpGet("file")] public FileContentResult Download() => File(new byte[0], "text/plain");
            [HttpPost("export"), ClientQuery] public FileContentResult Export() => File(new byte[0], "text/plain");
        }

        // A controller and actions named like the groups, and an action named all.
        [ApiController, Route("keys")]
        public class KeysController : ControllerBase
        {
            [HttpGet("all")] public ActionResult<int> All() => 1;
            [HttpGet("keys")] public ActionResult<int> Keys() => 2;
            [HttpGet("queries")] public ActionResult<int> Queries() => 3;
            [HttpGet("mutations")] public ActionResult<int> Mutations() => 4;
            [HttpPost("all")] public ActionResult<int> AllOf(int all) => all;
        }

        [ApiController, Route("queries")]
        public class QueriesController : ControllerBase
        {
            // Parameters named like what the file declares or TypeScript reserves, as values of the
            // params object and as route values, which are parameters of the factories.
            [HttpGet("{default}")]
            public ActionResult<string> Get(string @default, string? client, string? signal, string? rest, string? variables) => @default;

            [HttpGet("{client}/{signal}/{rest}/{variables}/{params}")]
            public ActionResult<string> Of(string client, string signal, string rest, string variables, string @params, [FromQuery] string options) => client;

            [HttpPost("{default}")]
            public ActionResult<string> Post(string @default, string? client, string? signal, string? variables) => @default;
        }

        [ApiController, Route("mutations")]
        public class MutationsController : ControllerBase
        {
            [HttpPost] public ActionResult<int> Run() => 1;
        }

        // Two Variables names that come out the same: Item + SetPrice and ItemSet + Price.
        [ApiController, Route("item")]
        public class ItemController : ControllerBase
        {
            [HttpPost("price")] public ActionResult<int> SetPrice(int price) => price;
        }

        [ApiController, Route("item-set")]
        public class ItemSetController : ControllerBase
        {
            [HttpPost("price")] public ActionResult<int> Price(int amount) => amount;
        }
        """;

    /// <summary>
    /// #335: actions that answer with a redirect, a challenge, a sign-in or a sign-out. A GET that
    /// answers with nothing else on success is a mutation, so it has no query; a GET with a success
    /// beside it, and one with <c>[ClientQuery]</c>, keep theirs.
    /// </summary>
    public const string NavigationBackend = """
        using System.Security.Claims;
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Http.HttpResults;
        using Microsoft.AspNetCore.Mvc;
        using SignWeave;

        namespace Backend;

        public record Lantern(int id, string name);

        [ApiController, Route("kiosk")]
        public class KioskController : ControllerBase
        {
            // Only navigations and errors: a mutation, no query.
            [HttpGet("handoff")]
            public Results<ChallengeHttpResult, NotFound> Handoff([FromQuery] string? destination) => TypedResults.Challenge();
            [HttpGet("leave")] public RedirectHttpResult Leave() => TypedResults.Redirect("/");
            [HttpGet("annotated"), ProducesResponseType(302)]
            public Results<ChallengeHttpResult, NotFound> Annotated() => TypedResults.Challenge();

            // A sign-in by POST: a mutation by its method, as before.
            [HttpPost("enter")] public SignInHttpResult Enter() => TypedResults.SignIn(new ClaimsPrincipal());

            // A success beside it, and an explicit query: queries.
            [HttpGet("lantern")]
            public Results<Ok<Lantern>, RedirectHttpResult> Lantern() => TypedResults.Ok(new Lantern(1, "a"));
            [HttpGet("explicit"), ClientQuery]
            public Results<ChallengeHttpResult, NotFound> Explicit() => TypedResults.Challenge();
        }
        """;

    /// <summary>The names of the entries of one group (<c>queries</c> or <c>mutations</c>) of the kiosk controller in a <c>queries.ts</c>.</summary>
    public static IReadOnlyList<string> KioskEntries(string queries, string group)
    {
        var kiosk = queries[queries.IndexOf("        kiosk: {", StringComparison.Ordinal)..];
        var start = kiosk.IndexOf("            " + group + ": {", StringComparison.Ordinal);
        var end = kiosk.IndexOf("\n            }", start, StringComparison.Ordinal);
        const string Indent = "                ";
        return kiosk[start..end].Split('\n').Skip(1)
            // The first line of each entry: a query with a params object has a body of several lines.
            .Where(line => line.StartsWith(Indent, StringComparison.Ordinal) && line.Length > Indent.Length && line[Indent.Length] is not ' ' and not '}')
            .Select(line => line.Trim())
            .Select(line => line[..line.IndexOf(':', StringComparison.Ordinal)])
            .ToList();
    }

    /// <summary>
    /// A script for Node that runs the generated file with a real <c>QueryClient</c> and an
    /// adapter that records the requests. It prints one line per check; the test compares them.
    /// </summary>
    public static string RuntimeScript(Framework framework) => $$"""
        import { QueryCache, QueryClient, MutationObserver, infiniteQueryOptions } from "{{framework.Package}}";
        import { ApiError, createBackendClient, createBackendQueries, isHandled, ok, type ItemsListParams } from "./client";
        import { markHandled, type HttpAdapter, type HttpRequest } from "./runtime/http-adapter";

        const requests: HttpRequest[] = [];
        let answer: (request: HttpRequest) => Promise<Response> = () => Promise.resolve(json(200, { id: 1, name: "a" }));
        function json(status: number, body: unknown): Response {
            return new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });
        }
        const adapter: HttpAdapter = { request: (request) => { requests.push(request); return answer(request); } };
        const client = createBackendClient({ baseUrl: "", adapter });
        const q = createBackendQueries(client);

        // The recipes of the guide (docs/guides/tanstack-query.md), run below.
        function appQueryClient(): QueryClient {
            // docs:begin tanstack-retry
            const queryClient = new QueryClient({
                defaultOptions: {
                    queries: {
                        // An answer below 500 (404, 403, 400) will not change on the next try, and one
                        // marked as handled has been dealt with: retry only the others, up to 3 times.
                        retry: (count, error) => !(isHandled(error) || (error instanceof ApiError && error.response.status < 500)) && count < 3,
                    },
                },
            });
            // docs:end tanstack-retry
            return queryClient;
        }

        function silentQueryClient(showError: (error: Error) => void): QueryClient {
            // docs:begin tanstack-handled
            const queryClient = new QueryClient({
                queryCache: new QueryCache({
                    // An error whose response a hook marked as handled (the session has ended, the
                    // page loads again) is shown by nobody.
                    onError: (error) => {
                        if (!isHandled(error)) showError(error);
                    },
                }),
            });
            // docs:end tanstack-handled
            return queryClient;
        }

        function itemPages(search: string | null) {
            // docs:begin tanstack-infinite
            // A key of its own, under the controller's prefix, and a queryFn that passes pageParam on.
            return infiniteQueryOptions({
                queryKey: [...q.items.keys.all(), "list", "infinite", { search }] as const,
                queryFn: ({ pageParam, signal }) => ok(client.rest.items.list({ page: pageParam, search }, { signal })),
                initialPageParam: 1,
                getNextPageParam: (lastPage, allPages) => (lastPage.length === 0 ? undefined : allPages.length + 1),
            });
            // docs:end tanstack-infinite
        }

        async function main(): Promise<void> {
            const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });

            // fetchQuery returns the body; the request is the client method's.
            const item = await queryClient.fetchQuery(q.items.queries.get(7, { tenant: "t1" }));
            console.log("body " + JSON.stringify(item));
            const first = requests[0]!;
            console.log("request " + first.method + " " + first.path + " " + first.operation.controller + "." + first.operation.action + " " + first.headers?.["X-Tenant"]);
            console.log("signal " + (first.signal instanceof AbortSignal));

            // A status that is no success rejects with ApiError.
            answer = () => Promise.resolve(json(404, { title: "missing" }));
            try {
                await queryClient.fetchQuery(q.items.queries.get(8, { tenant: null }));
                console.log("no error");
            } catch (error) {
                console.log("error " + (error instanceof ApiError) + " " + (error as ApiError).status);
            }

            // A query sends what its key says, also where the object it was made with has changed since,
            // as a component's own object does.
            {
                const params: ItemsListParams = { page: 1 };
                const options = q.items.queries.list(params);
                params.page = 2;
                requests.length = 0;
                answer = () => Promise.resolve(json(200, []));
                await queryClient.fetchQuery(options);
                console.log("copied " + JSON.stringify(options.queryKey[3]) + " " + JSON.stringify(requests[0]!.query));
            }

            // The copy reads what the method and the key read: the getters of a class too,
            {
                class Paging {
                    get page(): number { return 3; }
                    get search(): string { return "x"; }
                }
                const options = q.items.queries.list(new Paging());
                requests.length = 0;
                await queryClient.fetchQuery(options);
                console.log("getters " + JSON.stringify(options.queryKey[3]) + " " + JSON.stringify(q.items.keys.list(new Paging())[3]) + " " + JSON.stringify(requests[0]!.query));
            }

            // and without an object nothing, also where a value is named like a member every object inherits.
            {
                const kinds = (values: object): string => Object.entries(values).map(([name, value]) => name + " " + typeof value).join(", ");
                const options = q.items.queries.inherited();
                requests.length = 0;
                await queryClient.fetchQuery(options);
                console.log("inherited " + kinds(options.queryKey[3]) + " | " + kinds(q.items.keys.inherited()[3]) + " | " + kinds(requests[0]!.query ?? {}));
            }

            // The signal reaches the adapter: cancelling the query aborts the request.
            let aborted = false;
            answer = (request) => new Promise((_, reject) => request.signal!.addEventListener("abort", () => { aborted = true; reject(new Error("aborted")); }));
            const pending = queryClient.fetchQuery(q.items.queries.get(9, { tenant: null })).catch(() => undefined);
            await new Promise((resolve) => setTimeout(resolve, 10));
            await queryClient.cancelQueries({ queryKey: q.items.keys.get(9, { tenant: null }) });
            await pending;
            console.log("aborted " + aborted);

            // No body is null, not undefined.
            answer = () => Promise.resolve(new Response(null, { status: 204 }));
            console.log("empty " + JSON.stringify(await queryClient.fetchQuery(q.items.queries.empty())));

            // Keys: two ids are two entries, two tenants are two entries, an undefined member is no part of a key.
            const cache = new QueryClient();
            cache.setQueryData(q.items.keys.get(1, { tenant: null }), { id: 1, name: "one" });
            cache.setQueryData(q.items.keys.get(2, { tenant: null }), { id: 2, name: "two" });
            cache.setQueryData(q.items.keys.get(1, { tenant: "t" }), { id: 1, name: "tenant" });
            cache.setQueryData(q.items.keys.list({ page: 1 }), [] as { id: number; name: string }[]);
            cache.setQueryData(q.keys.keys.all_(), 1);
            console.log("entries " + cache.getQueryCache().findAll().length);
            console.log("same " + (cache.getQueryCache().find({ queryKey: ["backend", "items", "list", { page: 1 }], exact: true }) !== undefined));
            // keys.all() is a prefix: it invalidates every query of the controller and no other.
            await cache.invalidateQueries({ queryKey: q.items.keys.all() });
            const invalidated = cache.getQueryCache().findAll().map((query) => query.state.isInvalidated);
            console.log("invalidated " + invalidated.join(","));

            // A mutation calls the method with the variables in their places.
            requests.length = 0;
            answer = () => Promise.resolve(json(200, { id: 3, name: "b" }));
            const update = new MutationObserver(queryClient{{framework.AsCore}}, q.items.mutations.update());
            const updated = await update.mutate({ id: 3, body: { id: 3, name: "b" }, notify: true });
            const sent = requests[0]!;
            console.log("mutation " + sent.method + " " + sent.path + " " + JSON.stringify(sent.query) + " " + sent.body + " " + JSON.stringify(updated));
            const clear = new MutationObserver(queryClient{{framework.AsCore}}, q.items.mutations.clear());
            answer = () => Promise.resolve(json(200, 0));
            console.log("clear " + (await clear.mutate()));
            console.log("mutationKey " + JSON.stringify(q.items.mutations.update().mutationKey));

            // A key prefix per action: every query of get, whatever its parameters, and nothing else.
            {
                const queryClient = new QueryClient();
                queryClient.setQueryData(q.items.keys.get(1, { tenant: null }), { id: 1, name: "one" });
                queryClient.setQueryData(q.items.keys.get(2, { tenant: "t" }), { id: 2, name: "two" });
                queryClient.setQueryData(q.items.keys.list({ page: 1 }), [] as { id: number; name: string }[]);
                // docs:begin tanstack-action-prefix
                // Every query of the action get, whatever its parameters: a prefix of three parts.
                await queryClient.invalidateQueries({ queryKey: [...q.items.keys.all(), "get"] });
                // docs:end tanstack-action-prefix
                console.log("action prefix " + queryClient.getQueryCache().findAll().map((query) => query.state.isInvalidated).join(","));
            }

            // The retry recipe: a 404 is asked once, a 500 four times (the first try and 3 retries).
            const retrying = appQueryClient();
            for (const status of [404, 500]) {
                requests.length = 0;
                answer = () => Promise.resolve(json(status, { title: "no" }));
                await retrying.fetchQuery({ ...q.items.queries.get(status, { tenant: null }), retryDelay: 0 }).catch(() => undefined);
                console.log("retry " + status + " " + requests.length);
            }

            // The infinite query recipe: two pages, each with its pageParam.
            requests.length = 0;
            answer = (request) => Promise.resolve(json(200, [{ id: Number(request.query?.["page"]), name: "p" }]));
            const infinite = await new QueryClient().fetchInfiniteQuery({ ...itemPages("x"), pages: 2 });
            console.log("infinite " + infinite.pages.length + " " + requests.map((request) => JSON.stringify(request.query)).join(","));

            // The key names no server: two clients of one backend share the entries of one QueryClient.
            const shared = new QueryClient({ defaultOptions: { queries: { staleTime: Infinity } } });
            const otherServer = createBackendQueries(createBackendClient({ baseUrl: "https://other.example", adapter }));
            requests.length = 0;
            answer = () => Promise.resolve(json(200, { id: 1, name: "first server" }));
            await shared.fetchQuery(q.items.queries.get(1, { tenant: null }));
            answer = () => Promise.resolve(json(200, { id: 1, name: "second server" }));
            const fromOther = await shared.fetchQuery(otherServer.items.queries.get(1, { tenant: null }));
            console.log("shared " + requests.length + " " + fromOther.name);

            // What error can hold (#371): ApiError for a status that is no success, and what the
            // platform, the runtime or a function of the application throws, each as it was thrown.
            const kinds: string[] = [];
            const kind = async (run: () => Promise<unknown>): Promise<void> => {
                try {
                    await run();
                    kinds.push("none");
                } catch (error) {
                    kinds.push(error instanceof Error ? error.constructor.name : typeof error);
                }
            };
            answer = () => Promise.resolve(json(404, { title: "missing" }));
            await kind(() => queryClient.fetchQuery(q.items.queries.get(10, { tenant: null })));
            // A port nothing listens on: fetch fails.
            const closed = createBackendQueries(createBackendClient({ baseUrl: "http://127.0.0.1:9" }));
            await kind(() => queryClient.fetchQuery(closed.items.queries.get(11, { tenant: null })));
            // A path value the runtime refuses.
            await kind(() => queryClient.fetchQuery(q.queries.queries.get("", { client: null, signal: null, rest: null, variables: null })));
            // 200 without the declared body.
            answer = () => Promise.resolve(new Response(null, { status: 200 }));
            await kind(() => queryClient.fetchQuery(q.items.queries.get(12, { tenant: null })));
            // A headers function that throws.
            const failing = createBackendQueries(createBackendClient({ baseUrl: "http://127.0.0.1:9", headers: () => { throw new Error("no token"); } }));
            await kind(() => queryClient.fetchQuery(failing.items.queries.get(13, { tenant: null })));
            console.log("error kinds " + kinds.join(","));

            // #362: a response marked as handled fails the query with its ApiError, which says so;
            // a QueryCache.onError that skips handled errors shows only the other one.
            const shown: string[] = [];
            const silent = silentQueryClient((error) => shown.push(String(error)));
            requests.length = 0;
            answer = () => Promise.resolve(markHandled(json(503, { title: "maintenance" })));
            // The retry recipe does not try a handled error again, a 503 included.
            const handled = await silent.fetchQuery({ ...q.items.queries.get(14, { tenant: null }), retry: appQueryClient().getDefaultOptions().queries?.retry ?? false, retryDelay: 0 }).then(() => undefined, (error: unknown) => error);
            const asked = requests.length;
            answer = () => Promise.resolve(json(404, { title: "missing" }));
            await silent.fetchQuery({ ...q.items.queries.get(15, { tenant: null }), retry: false }).catch(() => undefined);
            console.log("handled " + (handled instanceof ApiError) + " " + isHandled(handled) + " " + asked + " " + shown.join(","));
        }

        main().catch((error) => { console.log("failed " + String(error)); throw error; });
        """;

    /// <summary>What <see cref="RuntimeScript"/> prints when everything works.</summary>
    public static readonly string[] RuntimeOutput =
    [
        "body {\"id\":1,\"name\":\"a\"}",
        "request GET /items/7 items.get t1",
        "signal true",
        "error true 404",
        "copied {\"page\":1} {\"page\":\"1\"}",
        "getters {\"page\":3,\"search\":\"x\"} {\"page\":3,\"search\":\"x\"} {\"page\":\"3\",\"search\":\"x\"}",
        "inherited constructor undefined, toString undefined | constructor undefined, toString undefined | constructor undefined, toString undefined",
        "aborted true",
        "empty null",
        "entries 5",
        "same true",
        "invalidated true,true,true,true,false",
        "mutation PUT /items/3 {\"notify\":\"true\"} {\"id\":3,\"name\":\"b\"} {\"id\":3,\"name\":\"b\"}",
        "clear 0",
        "mutationKey [\"backend\",\"items\",\"update\"]",
        "action prefix true,true,false",
        "retry 404 1",
        "retry 500 4",
        "infinite 2 {\"page\":\"1\",\"search\":\"x\"},{\"page\":\"2\",\"search\":\"x\"}",
        "shared 1 first server",
        "error kinds ApiError,TypeError,RangeError,SyntaxError,Error",
        "handled true true 1 ApiError: HTTP 404",
    ];

    /// <summary>
    /// A program of its own (#371): an application that registers <c>defaultError: unknown</c>,
    /// TanStack's strict choice, gets <c>unknown</c> for the generated queries and mutations too.
    /// </summary>
    public static string RegisteredErrorTypeTests(Framework framework) => $$"""
        import { createBackendQueries, type BackendClient } from "./client";

        declare module "{{framework.Package}}" {
            interface Register {
                defaultError: unknown;
            }
        }

        type Equal<A, B> = (<T>() => T extends A ? 1 : 2) extends (<T>() => T extends B ? 1 : 2) ? true : false;
        function assert<T extends true>(): T | void {}

        declare const client: BackendClient;
        const q = createBackendQueries(client);

        export function errors(): void {
            const options = q.items.queries.get(1, { tenant: null });
            type QueryError = Parameters<NonNullable<Exclude<typeof options.retry, boolean | number>>>[1];
            assert<Equal<QueryError, unknown>>();
            const mutation = q.items.mutations.create();
            type MutationError = Parameters<NonNullable<typeof mutation.onError>>[0];
            assert<Equal<MutationError, unknown>>();
        }
        """;

    /// <summary>
    /// Compile-time checks of the generated file: the type of <c>data</c> per shape of the answer,
    /// <c>error</c>, the Variables types, the keys as readonly tuples, the names, and calls that
    /// must not compile (<c>@ts-expect-error</c> fails the check where the line compiles).
    /// </summary>
    public static string TypeTests(Framework framework) => $$"""
        import { mutationOptions, queryOptions, QueryClient } from "{{framework.Package}}";
        import { ApiError, createBackendQueries, type BackendClient } from "./client";
        import { isHandled } from "{{framework.Entry}}";
        import type { ItemsCreateVariables, ItemsUpdateVariables, QueriesPostVariables, KeysAllOfVariables, ItemSetPriceVariables, ItemSetPriceVariables_ } from "./client";
        import type { Item, ItemsCreateVariables as ItemsCreateVariablesDto } from "./schema";

        type Equal<A, B> = (<T>() => T extends A ? 1 : 2) extends (<T>() => T extends B ? 1 : 2) ? true : false;
        function assert<T extends true>(): T | void {}

        declare const client: BackendClient;
        declare function showProblem(response: ApiError["response"]): void;
        declare function showOffline(error: Error): void;
        const q = createBackendQueries(client);
        const queryClient = new QueryClient();
        type DataOf<O> = O extends { queryFn?: infer F } ? (F extends (...args: never[]) => infer R ? Awaited<R> : never) : never;

        export async function data(): Promise<void> {
            // One success arm.
            const item = await queryClient.fetchQuery(q.items.queries.get(1, { tenant: "t" }));
            assert<Equal<typeof item, Item>>();
            // Several success arms: the union of their bodies.
            assert<Equal<DataOf<ReturnType<typeof q.items.queries.several>>, Item | string>>();
            // No body: null, not undefined, which TanStack does not take as a query's data.
            assert<Equal<DataOf<ReturnType<typeof q.items.queries.empty>>, null>>();
            // Any 2xx: unknown.
            assert<Equal<DataOf<ReturnType<typeof q.items.queries.untyped>>, unknown>>();
            // A body that may be null.
            assert<Equal<DataOf<ReturnType<typeof q.items.queries.maybe>>, Item | null>>();
            assert<Equal<DataOf<ReturnType<typeof q.items.queries.search>>, Item[]>>();
            // getQueryData is typed by the key's tag.
            // docs:begin tanstack-cache-typed
            const typed = queryClient.getQueryData(q.items.queries.get(1, { tenant: null }).queryKey); // Item | undefined
            const untyped = queryClient.getQueryData(q.items.keys.get(1, { tenant: null }));          // unknown
            // docs:end tanstack-cache-typed
            assert<Equal<typeof typed, Item | undefined>>();
            assert<Equal<typeof untyped, unknown>>();
            queryClient.setQueryData(q.items.queries.get(1, { tenant: null }).queryKey, { id: 1, name: "n" });
            // @ts-expect-error the tagged key takes only an Item
            queryClient.setQueryData(q.items.queries.get(1, { tenant: null }).queryKey, { id: "1" });
        }

        export function errors(): void {
            // #362: the framework's entry point exports isHandled, as client.ts does.
            void new QueryClient({ defaultOptions: { queries: { retry: (count, error) => !isHandled(error) && count < 3 } } });
            // TanStack's DefaultError, Error where the application registers none (#371).
            const options = q.items.queries.get(1, { tenant: null });
            type QueryError = Parameters<NonNullable<Exclude<typeof options.retry, boolean | number>>>[1];
            assert<Equal<QueryError, Error>>();
            const mutation = q.items.mutations.create();
            type MutationError = Parameters<NonNullable<typeof mutation.onError>>[0];
            assert<Equal<MutationError, Error>>();
            // instanceof ApiError narrows; the other branch is Error, not never.
            void mutationOptions({
                ...q.items.mutations.create(),
                onError: (error) => {
                    if (error instanceof ApiError) assert<Equal<typeof error, ApiError>>();
                    else assert<Equal<typeof error, Error>>();
                },
            });
            void mutationOptions({
                ...q.items.mutations.create(),
                // docs:begin tanstack-error-narrow
                onError: (error) => {
                    if (error instanceof ApiError) showProblem(error.response); // ApiError
                    else showOffline(error);                                    // Error
                },
                // docs:end tanstack-error-narrow
            });
            void queryOptions({
                ...q.items.queries.get(1, { tenant: null }),
                retry: (count, error) => {
                    // @ts-expect-error an Error has no response: narrow first
                    void error.response;
                    return !(error instanceof ApiError && error.response.status < 500) && count < 3;
                },
            });
            // What no longer compiles next to the options of a query: a handler typed with ApiError.
            void queryOptions({
                ...q.items.queries.get(1, { tenant: null }),
                // @ts-expect-error the error is Error: ApiError is not all that arrives
                retry: (count: number, error: ApiError) => error.response.status >= 500 && count < 3,
            });
            void queryOptions({
                ...q.items.queries.get(1, { tenant: null }),
                // @ts-expect-error so is throwOnError
                throwOnError: (error: ApiError) => error.response.status >= 500,
            });
            // Next to the options of a mutation, TanStack infers the error type from such a handler
            // again: it compiles, and the mutation's error is ApiError once more, which is not true.
            const annotated = mutationOptions({
                ...q.items.mutations.create(),
                onError: (error: ApiError) => void error.response.status,
            });
            type AnnotatedError = Parameters<NonNullable<typeof annotated.onError>>[0];
            assert<Equal<AnnotatedError, ApiError>>();
        }

        export function variables(): void {
            assert<Equal<ItemsCreateVariables, { body: ItemsCreateVariablesDto }>>();
            assert<Equal<ItemsUpdateVariables, { id: number; body: Item; notify?: boolean | null | undefined }>>();
            const update = q.items.mutations.update();
            type UpdateVariables = Parameters<NonNullable<typeof update.mutationFn>>[0];
            assert<Equal<UpdateVariables, ItemsUpdateVariables>>();
            // No parameters: void, so mutate() takes no argument.
            const clear = q.items.mutations.clear();
            type ClearVariables = Parameters<NonNullable<typeof clear.mutationFn>>[0];
            assert<Equal<ClearVariables, void>>();
            // A mutation's data is what ok() gives, undefined for no body.
            const remove = q.items.mutations.delete();
            type DeleteData = Awaited<ReturnType<NonNullable<typeof remove.mutationFn>>>;
            assert<Equal<DeleteData, undefined>>();
            const post: QueriesPostVariables = { default: "d", client: null, signal: null, variables: "v" };
            const allOf: KeysAllOfVariables = { all: 1 };
            void [post, allOf];
            // Item + SetPrice and ItemSet + Price give one name: the later one in the model gets a "_".
            assert<Equal<ItemSetPriceVariables, { price: number }>>();
            assert<Equal<ItemSetPriceVariables_, { amount: number }>>();
            assert<Equal<Parameters<NonNullable<ReturnType<typeof q.item.mutations.setPrice>["mutationFn"]>>[0], ItemSetPriceVariables>>();
            assert<Equal<Parameters<NonNullable<ReturnType<typeof q.itemSet.mutations.price>["mutationFn"]>>[0], ItemSetPriceVariables_>>();
        }

        export function keys(): void {
            assert<Equal<ReturnType<typeof q.items.keys.all>, readonly ["backend", "items"]>>();
            assert<Equal<ReturnType<typeof q.items.keys.get>, readonly ["backend", "items", "get", { readonly id: number; readonly tenant: string | null }]>>();
            assert<Equal<ReturnType<typeof q.keys.keys.all>, readonly ["backend", "keys"]>>();
            assert<Equal<ReturnType<typeof q.keys.keys.all_>, readonly ["backend", "keys", "all", {}]>>();
            assert<Equal<ReturnType<typeof q.queries.keys.get>, readonly ["backend", "queries", "get", { readonly default: string; readonly client: string | null; readonly signal: string | null; readonly rest: string | null; readonly variables: string | null }]>>();
            const key = q.items.keys.get(1, { tenant: null });
            // @ts-expect-error a key is readonly
            key[0] = "other";
            void queryOptions(q.items.queries.get(1, { tenant: null }));
            void mutationOptions(q.items.mutations.create());
        }

        export function names(): void {
            void q.keys.queries.keys();
            void q.keys.queries.queries();
            void q.keys.queries.mutations();
            void q.keys.queries.all();
            void q.keys.mutations.allOf();
            void q.queries.queries.of("c", "s", "r", "v", "p", { options: "o" });
            void q.queries.queries.get("d", { client: "c", signal: "s", rest: "r", variables: "v" });
            void q.mutations.mutations.run();
        }

        export function wrong(): void {
            // @ts-expect-error id is a number
            q.items.queries.get("1", { tenant: null });
            // @ts-expect-error a required parameter is missing
            q.items.queries.get();
            // @ts-expect-error a value the action does not have
            q.items.queries.list({ pages: 1 });
            // @ts-expect-error nor in a key
            q.items.keys.list({ pages: 1 });
            // @ts-expect-error no such member
            q.items.mutations.create({ body: { note: "x" } });
            const create = q.items.mutations.create();
            // @ts-expect-error a mutation takes one object with the parameters by name
            void create.mutationFn?.({ note: "x" }, undefined as never);
            // @ts-expect-error a file download has no query
            void q.items.queries.download;
            // @ts-expect-error nor a key
            void q.items.keys.download;
            // @ts-expect-error a query classified on purpose that answers a file has none either
            void q.items.queries.export;
        }
        """;
}
