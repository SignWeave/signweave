namespace SignWeave.Tests.TanStack;

/// <summary>
/// #412: the section "A key of your own" of the TanStack Query guide (docs/guides/tanstack-query.md),
/// for the vue and react targets: queries under keys the application chooses, and loading everything
/// about one resource again when a hub event names it. Linked into the React tests as well.
/// </summary>
internal static class OwnKeyCases
{
    /// <summary>A backend with two controllers that answer about one lantern, and a hub that says which one changed.</summary>
    public const string Backend = """
        using System.Collections.Concurrent;
        using Microsoft.AspNetCore.Builder;
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Http.HttpResults;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.AspNetCore.SignalR;
        using Microsoft.Extensions.DependencyInjection;

        namespace Harbor;

        public static class Startup
        {
            public static void Configure(IServiceCollection services) => services.AddSignalR();
            public static void Map(WebApplication app) => app.MapHub<HarborHub>("/hubs/harbor");
        }

        public record Lantern(int id, string name);

        public record LanternEdit(string name);

        public record Inspection(string by);

        public record Keeper(string name);

        public interface IHarborReceiver
        {
            Task LanternChanged(int id);
        }

        // Ready: answered only once the hub sends its events to the connection. The start alone is
        // over a moment earlier: the server answers the handshake before it registers the connection.
        public class HarborHub : Hub<IHarborReceiver> { public Task Ready() => Task.CompletedTask; }

        [ApiController, Route("lanterns")]
        public class LanternsController(IHubContext<HarborHub, IHarborReceiver> hub) : ControllerBase
        {
            private static readonly ConcurrentDictionary<int, Lantern> Lanterns = new(
                Enumerable.Range(1, 3).Select(id => KeyValuePair.Create(id, new Lantern(id, "Beacon"))));

            [HttpGet] public Lantern[] List(int page = 1) => page == 1 ? [.. Lanterns.Values.OrderBy(lantern => lantern.id)] : [];

            [HttpGet("{id}")] public Lantern Get(int id) => Lanterns[id];

            // The last inspection; 204 where there was none.
            [HttpGet("{id}/inspection")] public Results<Ok<Inspection>, NoContent> Inspection(int id)
                => id == 2 ? TypedResults.Ok(new Inspection("Tide")) : TypedResults.NoContent();

            [HttpPut("{id}")]
            public async Task<Lantern> Update(int id, LanternEdit body)
            {
                var lantern = Lanterns[id] = new Lantern(id, body.name);
                await hub.Clients.All.LanternChanged(id);
                return lantern;
            }
        }

        [ApiController, Route("keepers")]
        public class KeepersController : ControllerBase
        {
            [HttpGet] public Keeper[] List(int lanternId, int page = 1) => [new Keeper($"{lanternId}-{page}")];
        }
        """;

    /// <summary>The application's own file, which the guide shows: <c>lanterns.ts</c>.</summary>
    public static string Lanterns(TanStackQueryCases.Framework framework) => $$"""
        import { queryOptions, type QueryClient } from "{{framework.Package}}";
        import { createHarborQueries, ok, type HarborClient, type HarborQueries } from "./client";

        // docs:begin tanstack-own-key
        /** What we show about one lantern, whichever controller answers, under ["lantern", id, …]. */
        export function lanternQueries(client: HarborClient) {
            return {
                details: (id: number) => queryOptions({
                    queryKey: ["lantern", id, "details"],
                    queryFn: ({ signal }) => ok(client.rest.lanterns.get(id, { signal })),
                }),
                keepers: (id: number, page: number) => queryOptions({
                    queryKey: ["lantern", id, "keepers", { page }],
                    queryFn: ({ signal }) => ok(client.rest.keepers.list({ lanternId: id, page }, { signal })),
                }),
                // The server answers 204 where there was no inspection, and ok() gives undefined then.
                inspection: (id: number) => queryOptions({
                    queryKey: ["lantern", id, "inspection"],
                    queryFn: async ({ signal }) => (await ok(client.rest.lanterns.inspection(id, { signal }))) ?? null,
                }),
            };
        }
        // docs:end tanstack-own-key

        // docs:begin tanstack-one-resource
        /** Marks everything about one lantern stale. What a page shows of it loads again at once. */
        export async function lanternChanged(queryClient: QueryClient, q: HarborQueries, id: number): Promise<void> {
            await Promise.all([
                // The queries of its controller, except those about another lantern. A list has no id.
                queryClient.invalidateQueries({
                    queryKey: q.lanterns.keys.all(),
                    predicate: ({ queryKey }) => {
                        const values = queryKey[3] as { id?: number } | undefined;
                        return values?.id === undefined || values.id === id;
                    },
                }),
                // One action of another controller, by the name the value has there: every page of it.
                queryClient.invalidateQueries({ queryKey: [...q.keepers.keys.all(), "list", { lanternId: id }] }),
                // The keys of our own.
                queryClient.invalidateQueries({ queryKey: ["lantern", id] }),
            ]);
        }
        // docs:end tanstack-one-resource

        // docs:begin tanstack-one-resource-hub
        /** Call it once, where you make the client and the QueryClient, not in a component. */
        export function followLanterns(client: HarborClient, queryClient: QueryClient): () => void {
            const q = createHarborQueries(client);
            return client.hubs.harbor.client.onLanternChanged((id) => void lanternChanged(queryClient, q, id));
        }
        // docs:end tanstack-one-resource-hub
        """;

    /// <summary>
    /// What the guide says about types: a generated query's options do not take another key, and an
    /// own key made with <c>queryOptions</c> types the data as a generated one does.
    /// </summary>
    public static string TypeTests(TanStackQueryCases.Framework framework) => $$"""
        import { queryOptions, type QueryClient } from "{{framework.Package}}";
        import type { HarborQueries } from "./client";
        import type { lanternQueries } from "./lanterns";
        import type { Inspection, Keeper, Lantern } from "./schema";

        type Equal<A, B> = (<T>() => T extends A ? 1 : 2) extends (<T>() => T extends B ? 1 : 2) ? true : false;
        function assert<T extends true>(): T | void {}

        export function types(queryClient: QueryClient, q: HarborQueries, about: ReturnType<typeof lanternQueries>): void {
            // @ts-expect-error the generated options fix the type of the key
            queryOptions({ ...q.lanterns.queries.get(1), queryKey: ["lantern", 1, "details"] });
            // @ts-expect-error the same with a tuple
            queryOptions({ ...q.lanterns.queries.get(1), queryKey: ["lantern", 1, "details"] as const });
            // @ts-expect-error the same where the options are used at once
            void queryClient.fetchQuery({ ...q.lanterns.queries.get(1), queryKey: ["lantern", 1, "details"] });

            const details = queryClient.getQueryData(about.details(1).queryKey);
            assert<Equal<typeof details, Lantern | undefined>>();
            const keepers = queryClient.getQueryData(about.keepers(1, 1).queryKey);
            assert<Equal<typeof keepers, Keeper[] | undefined>>();
            const inspection = queryClient.getQueryData(about.inspection(1).queryKey);
            assert<Equal<typeof inspection, Inspection | null | undefined>>();
        }
        """;

    /// <summary>Runs the examples with a real <c>QueryClient</c> against the hosted backend at <paramref name="baseUrl"/>.</summary>
    public static string Script(TanStackQueryCases.Framework framework, string baseUrl) => $$"""
        import { LogLevel } from "@microsoft/signalr";
        import { QueryClient, QueryObserver } from "{{framework.Package}}";
        import { createHarborClient, createHarborQueries, ok } from "./client";
        import { followLanterns, lanternQueries } from "./lanterns";

        const requests: string[] = [];
        let signal: AbortSignal | null | undefined;
        // Set, a request waits this long before it is sent, so that it can be cancelled.
        let delay = 0;
        const client = createHarborClient({
            baseUrl: "{{baseUrl}}",
            fetch: async (input, init) => {
                requests.push(`${init?.method ?? "GET"} ${String(input).replace("{{baseUrl}}", "")}`);
                signal = init?.signal;
                if (delay > 0) await new Promise((resolve) => setTimeout(resolve, delay));
                return fetch(input, init);
            },
            configureHubs: (builder) => { builder.configureLogging(LogLevel.None); },
        });
        const q = createHarborQueries(client);
        const about = lanternQueries(client);
        // An entry stays fresh until something marks it stale.
        const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: Infinity } } });

        const text = (keys: readonly (readonly unknown[])[]) => keys.map((key) => JSON.stringify(key)).sort().join(" ");
        const entries = (stale: boolean) => text(queryClient.getQueryCache().getAll().filter((query) => query.state.isInvalidated === stale).map((query) => query.queryKey));
        async function until(condition: () => boolean): Promise<void> {
            for (let i = 0; i < 500 && !condition(); i++) await new Promise((resolve) => setTimeout(resolve, 10));
            if (!condition()) throw new Error("the condition did not come true; requests " + requests.join(","));
        }

        async function ownKeys(): Promise<void> {
            // The same operation under two keys: two entries and two requests.
            await queryClient.fetchQuery(q.lanterns.queries.get(1));
            await queryClient.fetchQuery(about.details(1));
            console.log("two keys: " + requests.join(","));
            await queryClient.invalidateQueries({ queryKey: q.lanterns.keys.all() });
            console.log("keys.all(): stale " + entries(true) + " fresh " + entries(false));

            // 204: null under the own key, as in the generated query. undefined is no data for TanStack.
            console.log("inspection " + (await queryClient.fetchQuery(about.inspection(1))) + " " + (await queryClient.fetchQuery(q.lanterns.queries.inspection(1))));
            const logged = console.error;
            console.error = () => undefined;
            await queryClient.fetchQuery({ queryKey: ["bare"], queryFn: () => ok(client.rest.lanterns.inspection(1)) }).then(
                (value) => console.log("without null: " + value),
                (error: unknown) => console.log("without null: " + (error as Error).message));
            console.error = logged;

            // The signal the query function hands on: a cancelled query ends its request.
            delay = 200;
            const pending = queryClient.fetchQuery(about.keepers(1, 1)).catch((error: unknown) => (error as Error).constructor.name);
            await until(() => requests.at(-1) === "GET /keepers?lanternId=1&page=1");
            await queryClient.cancelQueries({ queryKey: ["lantern", 1, "keepers"] });
            console.log("cancelled: " + (await pending) + ", request aborted " + signal?.aborted);
            delay = 0;
        }

        async function oneResource(): Promise<void> {
            queryClient.clear();
            for (const options of [
                q.lanterns.queries.get(1), q.lanterns.queries.get(2), q.lanterns.queries.inspection(1), q.lanterns.queries.inspection(2),
                q.lanterns.queries.list(), q.lanterns.queries.list({ page: 2 }),
                q.keepers.queries.list({ lanternId: 1 }), q.keepers.queries.list({ lanternId: 1, page: 2 }), q.keepers.queries.list({ lanternId: 2 }),
                about.details(1), about.details(2), about.keepers(1, 1), about.keepers(2, 1),
            ]) await queryClient.fetchQuery(options as never);
            // Keys of the application under the controller's prefix, one with no fourth part.
            queryClient.setQueryData([...q.lanterns.keys.all(), "list", "infinite", { search: "" }], []);
            queryClient.setQueryData([...q.lanterns.keys.all(), "count"], 3);

            // A page shows the lantern; the event names it.
            const page = new QueryObserver(queryClient as never, q.lanterns.queries.get(1) as never);
            const leave = page.subscribe(() => undefined);
            const unfollow = followLanterns(client, queryClient);
            await client.hubs.harbor.start();
            await client.hubs.harbor.client.ready();
            requests.length = 0;
            await ok(client.rest.lanterns.update(1, { name: "Tide" }));
            await until(() => queryClient.getQueryData(q.lanterns.queries.get(1).queryKey)?.name === "Tide");
            await until(() => queryClient.getQueryState(about.details(1).queryKey)?.isInvalidated === true);
            console.log("event: " + requests.join(","));
            console.log("stale " + entries(true));
            console.log("fresh " + entries(false));

            // An event sent while the connection is down does not come later.
            await client.hubs.harbor.stop();
            requests.length = 0;
            await ok(client.rest.lanterns.update(1, { name: "Quay" }));
            const connected: string[] = [];
            const unwatch = client.hubs.harbor.onStateChanged((state) => connected.push(state));
            await client.hubs.harbor.start();
            await new Promise((resolve) => setTimeout(resolve, 100));
            console.log("missed: " + requests.join(",") + " states " + connected.join(","));
            unwatch();
            unfollow();
            leave();
        }

        // Whatever failed, the connection closes, so that Node exits and the output shows the failure (#303).
        ownKeys().then(oneResource)
            .catch((error: unknown) => console.log("failed: " + (error instanceof Error ? error.stack : error)))
            .finally(() => client.stop());
        """;

    /// <summary>What <see cref="Script"/> prints when everything works.</summary>
    public static readonly string[] Output =
    [
        "two keys: GET /lanterns/1,GET /lanterns/1",
        // keys.all() reaches the generated entry only.
        """keys.all(): stale ["harbor","lanterns","get",{"id":1}] fresh ["lantern",1,"details"]""",
        "inspection null null",
        """without null: ["bare"] data is undefined""",
        "cancelled: CancelledError, request aborted true",
        // The page's lantern loads again; the rest is only marked, and loads when it is shown.
        "event: PUT /lanterns/1,GET /lanterns/1",
        "stale "
            + """["harbor","keepers","list",{"lanternId":1,"page":2}] ["harbor","keepers","list",{"lanternId":1}] """
            + """["harbor","lanterns","count"] ["harbor","lanterns","inspection",{"id":1}] """
            + """["harbor","lanterns","list","infinite",{"search":""}] ["harbor","lanterns","list",{"page":2}] ["harbor","lanterns","list",{}] """
            + """["lantern",1,"details"] ["lantern",1,"keepers",{"page":1}]""",
        "fresh "
            + """["harbor","keepers","list",{"lanternId":2}] ["harbor","lanterns","get",{"id":1}] ["harbor","lanterns","get",{"id":2}] """
            + """["harbor","lanterns","inspection",{"id":2}] ["lantern",2,"details"] ["lantern",2,"keepers",{"page":1}]""",
        "missed: PUT /lanterns/1 states Connecting,Connected",
    ];
}
