using SignWeave.Roslyn.Extraction;
using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;
using Xunit;
using TsFile = SignWeave.Generators.TypeScript.EmittedFile;

namespace SignWeave.Generators.Vue.Tests.TanStack;

/// <summary>
/// #372: the patterns of the Vue section of the TanStack Query guide (docs/guides/tanstack-query.md),
/// run in Node with Vue's reactivity, the generated plugin and composables, vue-query's plugin and a
/// stubbed <c>fetch</c>: showing a query's error, a form filled from a query, and a save that loads
/// the data again before it navigates. #384: the error of a reload after the form is filled, and a
/// list with parameters before a navigation. #391: what a mutation keeps, and writing a mutation's
/// answer into a query. #390: a query function of the application's own that reads a header of the
/// answer, under the generated key.
/// </summary>
public sealed class VueQueryPatternsTests
{
    private const string Backend = """
        using Microsoft.AspNetCore.Mvc;

        namespace Harbor;

        public record Lantern(int id, string name, int brightness);

        public record LanternEdit(string name, int brightness);

        [ApiController, Route("lanterns")]
        public class LanternsController : ControllerBase
        {
            [HttpGet] public ActionResult<Lantern[]> List() => new Lantern[0];
            [HttpGet("{id}")] public ActionResult<Lantern> Get(int id) => new Lantern(id, "", 0);
            [HttpPut("{id}")] public ActionResult<Lantern> Update(int id, LanternEdit body) => new Lantern(id, body.name, body.brightness);
        }

        public record Kiosk(int id, string name);

        public class KioskFilter
        {
            public string? name { get; set; }
            public bool? open { get; set; }
        }

        // #384: a list whose key carries a request (page, page size, search).
        [ApiController, Route("kiosks")]
        public class KiosksController : ControllerBase
        {
            [HttpGet] public ActionResult<Kiosk[]> List(int page = 1, int pageSize = 20, string? search = null) => new Kiosk[0];
            [HttpGet("filtered")] public ActionResult<Kiosk[]> Filtered([FromQuery] KioskFilter filter, int page = 1) => new Kiosk[0];
            [HttpPut("{id}")] public ActionResult<Kiosk> Update(int id, Kiosk body) => body;
        }

        public record VaultUnlock(string passphrase);

        public record VaultKey(string key);

        // #391: a mutation that sends a secret.
        [ApiController, Route("vaults")]
        public class VaultsController : ControllerBase
        {
            [HttpPost("{id}/unlock")] public ActionResult<VaultKey> Unlock(int id, VaultUnlock body) => new VaultKey("");
        }
        """;

    private static IReadOnlyList<TsFile> Generate()
    {
        var model = SymbolExtractor.ExtractFromCompilation(InlineBackend.Compile(Backend), new ExtractionOptions
        {
            GeneratorVersion = Sample.GeneratorVersion,
            SourceProjectName = "Harbor",
            Target = "vue",
            Config = TestConfig.WithoutValidationArm(),
        }).Model;
        return VueGenerator.Generate(model, new GeneratorOptions { GeneratorVersion = Sample.GeneratorVersion, TanStackQuery = true });
    }

    [TypeScriptFact]
    public void The_Patterns_Of_The_Guide_Run()
    {
        var output = TypeScriptCheck.Run([.. Generate().Select(file => (file.RelativePath, file.Contents)), ("main.ts", Script)], "main.ts");

        string[] expected =
            [
                // use<Backend>Queries() takes the client of SignWeave's plugin, and throws without it.
                "no plugin: useHarborClient() found no HarborClient: install one with app.use(HarborClientPlugin, createHarborClient({ baseUrl })), or call provideHarborClient(client) in the setup() of a parent component.",
                // With TanStack's default retry (a browser's: 3), a failing query asks four times, and
                // onResponse runs for each answer; error is set once, after the last try.
                "error requests 4 responses 4 shown 1",
                // A refetch that fails again sets a new error, which the watch shows again.
                "error again shown 2",
                // An error whose response onResponse marked as handled is not shown.
                "handled error true shown 2",
                // After an invalidation the cache still holds the old lantern while the new one loads.
                "form at once Beacon, waiting Signal",
                // A new id on the same component fills the form again.
                "form after a new id Kiosk",
                // #384: a reload on focus that fails after the form is filled sets error; the data
                // and the form stay. The status is error although data is set.
                "focus after filled: started 1 status error isError true isSuccess false requests 4 filled true error true data Signal form Signal",
                // An invalidation that fails after the form is filled does the same.
                "invalidation after filled: requests 4 filled true error true data Signal",
                // A query that does not load again on focus: no request started.
                "refetchOnWindowFocus false: started 0 fetching false requests 0 error false",
                // The list observed on the same page: a returned invalidateQueries loads it again
                // before the onSuccess of mutate runs.
                "same page navigate /lanterns after PUT /lanterns/1,GET /lanterns list Tide",
                // Without the return, mutate's onSuccess runs before the list has loaded again.
                "no return navigate after PUT /lanterns/1 list Tide",
                // The list on another page, not observed: invalidateQueries only marks it stale.
                "other page, invalidateQueries: navigate after PUT /lanterns/1 cached list Quay",
                // refetchQueries loads it, observed or not.
                "other page, refetchQueries: navigate after PUT /lanterns/1,GET /lanterns cached list Vault",
                // mutate's onSuccess runs for the last call only.
                "two calls navigated 1",
                // mutate's onSuccess does not run once the component is gone.
                "unmounted navigated false",
                // #384: a list with parameters. One GET before the navigation, of the page the list
                // starts with; the other cached pages are marked stale and not loaded.
                "parameters: navigate after PUT /kiosks/1,GET /kiosks?page=1&pageSize=20; requests in all 2; invalidated page 1 false, page 2 true, search true",
                // The other order: the invalidation marks page 1 again after its reload.
                "reversed: invalidated page 1 true",
                // A generated key names every parameter, search as well when it is not given.
                "key members page,pageSize,search search in key true",
                // It reaches the page without a search only, with exact or without.
                "generated key: navigate after PUT /kiosks/1,GET /kiosks?page=1&pageSize=20",
                "generated key, exact: navigate after PUT /kiosks/1,GET /kiosks?page=1&pageSize=20",
                // TanStack matches an object of a key member by member: without the member search,
                // the page with a search is reached as well.
                "key without search: navigate after PUT /kiosks/1,GET /kiosks?page=1&pageSize=20,GET /kiosks?page=1&pageSize=20&search=Tide",
                // Three parts reach every page.
                "every page: navigate after PUT /kiosks/1,GET /kiosks?page=1&pageSize=20,GET /kiosks?page=2&pageSize=20,GET /kiosks?page=1&pageSize=20&search=Tide",
                // list() is an entry of its own next to list(1, 20), and keys.list() reaches only it.
                "entries 4",
                "keys.list(): navigate after PUT /kiosks/1,GET /kiosks",
                // keys.list(1, 20) does not reach the entry of list(): nothing loads before the navigation.
                "only list() cached, keys.list(1, 20): navigate after PUT /kiosks/1",
                // An object from the query is in the key as it was given, and matched member by member:
                // a key with fewer members reaches the request with more.
                "filtered key {\"filter\":{\"open\":true},\"page\":1}",
                "fewer members of the object: navigate after PUT /kiosks/1,GET /kiosks/filtered?name=Tide&open=true&page=1",
                // Reloading every cached page: one that fails holds the mutation through its retries.
                "everything: navigate after 4 requests of the failing page, 7 in all",
                // #391: a mutation keeps variables and data in its result and in the mutation cache
                // while a component observes it, past its gcTime; the gcTime counts from the unmount.
                "kept while observed: result {\"id\":1,\"body\":{\"passphrase\":\"Beacon\"}} {\"key\":\"K-Beacon\"}; cache {\"id\":1,\"body\":{\"passphrase\":\"Beacon\"}} {\"key\":\"K-Beacon\"} gcTime 20",
                "unmounted: cache at once 1, after its gcTime 0",
                // The default gcTime is 5 minutes.
                "default: cache {\"id\":1,\"body\":{\"passphrase\":\"Signal\"}} {\"key\":\"K-Signal\"} gcTime 300000",
                // reset() alone empties the result; the cache keeps both for the gcTime.
                "reset only: result undefined; cache {\"id\":1,\"body\":{\"passphrase\":\"Signal\"}} {\"key\":\"K-Signal\"} gcTime 300000",
                // gcTime 0 and reset() in mutate's onSettled: nothing is kept.
                // gcTime 0 without reset(): kept while observed, until the next mutate starts.
                "gcTime 0 only: observed {\"id\":1,\"body\":{\"passphrase\":\"Crate\"}} {\"key\":\"K-Crate\"} gcTime 0; after the next mutate {\"id\":1,\"body\":{\"passphrase\":\"Jetty\"}} {\"key\":\"K-Jetty\"} gcTime 0",
                "forget: shown K-Tide; result idle undefined undefined; cache nothing",
                // Left before the answer, mutate's callbacks do not run; gcTime 0 drops it all the same.
                "forget, left before the answer: shown K-Tide; cache nothing",
                "mutateAsync, reset in finally: K-Dock; result undefined; cache nothing",
                // useMutation's callbacks run before mutate's.
                "reset in useMutation none: useMutation onSuccess > useMutation onSettled > mutate onSuccess > mutate onSettled; status success",
                // A reset() in useMutation's callbacks detaches the observer: mutate's callbacks do not
                // run. mutateAsync still resolves.
                "reset in useMutation onSuccess: useMutation onSuccess > useMutation onSettled; status idle",
                "mutateAsync resolves K-Pier",
                "reset in useMutation onSettled: useMutation onSuccess > useMutation onSettled; status idle",
                "mutateAsync resolves K-Pier",
                // #391: writing an answer into a query. useMutation's onSuccess runs after the page is
                // left, mutate's does not; a plain setQueryData creates a query with the default gcTime.
                "left, plain setQueryData: mutate onSuccess false; {\"id\":1,\"name\":\"Signal\",\"brightness\":3} gcTime 300000 invalidated false",
                // Writing only into a query that exists creates none.
                "left, written into an existing query only: no query",
                // A reload under way that read the lantern before the mutation overwrites the answer.
                "order A, plain write: {\"id\":1,\"name\":\"Beacon\",\"brightness\":5} invalidated false; GETs sent after the answer 0",
                "order A, cancel and write: {\"id\":1,\"name\":\"Tide\",\"brightness\":5} invalidated false; GETs sent after the answer 0",
                // cancelQueries puts the query back to its state before the reload, still invalidated;
                // setQueryData then clears the mark, and nothing loads.
                "after cancelQueries: {\"id\":1,\"name\":\"Beacon\",\"brightness\":3} idle invalidated true",
                // Where the reload has read another write after the mutation, the answer lacks it: cancel
                // and write, or waiting for the reload and writing, keep the answer, and nothing loads.
                "order B, cancel and write: {\"id\":1,\"name\":\"Tide\",\"brightness\":3} invalidated false; GETs sent after the answer 0",
                "order B, wait for the reload and write: {\"id\":1,\"name\":\"Tide\",\"brightness\":3} invalidated false; GETs sent after the answer 0",
                // Cancel, write and invalidate: right in both orders, with one GET where the query is
                // observed; one that is not stays marked stale.
                "order A, the example: {\"id\":1,\"name\":\"Tide\",\"brightness\":5} invalidated false; GETs sent after the answer 1",
                "order B, the example: {\"id\":1,\"name\":\"Tide\",\"brightness\":5} invalidated false; GETs sent after the answer 1",
                "order A, not observed, the example: {\"id\":1,\"name\":\"Tide\",\"brightness\":5} invalidated true; GETs sent after the answer 0",
                "order B, not observed, the example: {\"id\":1,\"name\":\"Tide\",\"brightness\":3} invalidated true; GETs sent after the answer 0",
                // cancelQueries ends the reload for whoever waits on it: fetchQuery, ensureQueryData and
                // refetchQueries resolve with the old data, before the new reload.
                "waiting on the reload: {\"id\":1,\"name\":\"Beacon\",\"brightness\":3}, {\"id\":1,\"name\":\"Beacon\",\"brightness\":3}, {\"id\":1,\"name\":\"Beacon\",\"brightness\":3}; then {\"id\":1,\"name\":\"Tide\",\"brightness\":5} gcTime 300000 invalidated false",
                // invalidateQueries does not load a query with enabled false or staleTime "static": it
                // keeps the answer, marked invalidated.
                "enabled false: {\"id\":1,\"name\":\"Tide\",\"brightness\":3} gcTime 300000 invalidated true; GETs 0",
                "static: {\"id\":1,\"name\":\"Tide\",\"brightness\":3} gcTime 300000 invalidated true; GETs 0",
                // #390: the Date header of the answer gives the server's clock, a minute ahead; the
                // data is the body, in the entry of the generated query.
                "clock offset about 60 s true, data 1, same entry true",
                // An arm kept as query data: structural sharing does not see its headers (not
                // enumerable). An equal answer keeps the first object with the first answer's Date;
                // a changed answer is a copy without headers.
                "arm as data: equal answer keeps the first true, first date true, changed answer headers undefined true",
            ];
        Assert.Equal(string.Join("\n", expected), string.Join("\n", output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)));
    }

    private const string Script = """
        import { QueryClient, VueQueryPlugin, environmentManager, focusManager, useMutation, useQuery, useQueryClient } from "@tanstack/vue-query";
        import { createApp, effectScope, reactive, ref, watch, type App } from "vue";
        import { ApiError, createHarborClient, handled, isHandled, useHarborQueries } from "./client";
        import { HarborClientPlugin, useHarborClient } from "./composables/useHarborClient";
        import type { Lantern, VaultKey } from "./schema";

        // The server: lanterns a test changes, and the requests it has answered.
        const lanterns = new Map<number, Lantern>([[1, { id: 1, name: "Beacon", brightness: 3 }]]);
        const requests: string[] = [];
        let status = 200;
        // The kiosk list answers 500 for this search.
        let failingSearch: string | null = "none";
        // Requests sent, counted when they start.
        let started = 0;
        // #391: a test holds the answer of the next GET or PUT of one lantern. It is the lantern as
        // it was when the request arrived (a PUT writes it then), and is sent when the hold ends.
        const holds: { GET?: Promise<void>; PUT?: Promise<void> } = {};
        // GETs sent, counted when they start.
        let gets = 0;
        // How far the server's clock is ahead, in the Date header of every answer.
        let serverAhead = 0;
        globalThis.fetch = async (input: RequestInfo | URL, init?: RequestInit): Promise<Response> => {
            const url = new URL(String(input));
            const method = init?.method ?? "GET";
            started++;
            if (method === "GET") gets++;
            const hold = holds[method as "GET" | "PUT"];
            if (hold !== undefined && /^\/lanterns\/\d+$/.test(url.pathname)) {
                delete holds[method as "GET" | "PUT"];
                const id = Number(url.pathname.split("/")[2]);
                if (method === "PUT") lanterns.set(id, { id, ...(JSON.parse(String(init?.body)) as { name: string; brightness: number }) });
                const answer = { ...lanterns.get(id)! };
                await hold;
                requests.push(method + " " + url.pathname);
                return new Response(JSON.stringify(answer), { status: 200, headers: { "Content-Type": "application/json" } });
            }
            await new Promise((resolve) => setTimeout(resolve, 5));
            // Logged when it is answered.
            requests.push(method + " " + url.pathname + url.search);
            const json = (code: number, body: unknown) =>
                new Response(JSON.stringify(body), { status: code, headers: { "Content-Type": "application/json", Date: new Date(Date.now() + serverAhead).toUTCString() } });
            if (url.pathname.startsWith("/kiosks")) {
                if (method === "PUT") return json(200, JSON.parse(String(init?.body)));
                if (url.searchParams.get("search") === failingSearch) return json(500, { title: "down" });
                return json(200, [{ id: 1, name: "Kiosk" + url.search }]);
            }
            if (url.pathname.startsWith("/vaults")) return json(200, { key: "K-" + (JSON.parse(String(init?.body)) as { passphrase: string }).passphrase });
            if (status !== 200) return json(status, { title: "no" });
            const id = Number(url.pathname.split("/")[2]);
            if (method === "PUT") {
                const edit = JSON.parse(String(init?.body)) as { name: string; brightness: number };
                lanterns.set(id, { id, ...edit });
                return json(200, lanterns.get(id));
            }
            return url.pathname === "/lanterns" ? json(200, [...lanterns.values()]) : json(200, lanterns.get(id));
        };

        async function until(condition: () => boolean): Promise<void> {
            for (let i = 0; i < 400 && !condition(); i++) await new Promise((resolve) => setTimeout(resolve, 5));
            if (!condition()) throw new Error("timed out");
        }

        // A component: its setup() in the application's injection context and an effect scope of its own.
        function mount<T>(app: App, setup: () => T): { result: T; unmount: () => void } {
            const scope = effectScope(true);
            const result = app.runWithContext(() => scope.run(setup)!);
            return { result, unmount: () => scope.stop() };
        }

        function lanternErrors(props: { id: number }, showError: (error: Error) => void) {
            const q = useHarborQueries();
            // docs:begin tanstack-vue-error
            const lantern = useQuery(() => q.lanterns.queries.get(props.id));

            // A query takes no onError in TanStack Query 5: watch its error. It is set once the last
            // try has failed; a refetch that fails again sets a new one.
            watch(lantern.error, (error) => {
                if (error && !isHandled(error)) showError(error);
            });
            // docs:end tanstack-vue-error
            return lantern;
        }

        function lanternForm(props: { id: number }) {
            const q = useHarborQueries();
            // docs:begin tanstack-vue-form
            const lantern = useQuery(() => q.lanterns.queries.get(props.id));
            const form = reactive({ name: "", brightness: 0 });
            const filled = ref(false);

            // Another lantern in the same component (vue-router reuses it for /lanterns/:id): fill again.
            watch(() => props.id, () => { filled.value = false; });
            // Fill the form once, from data that is not loading again. After an invalidation the cache
            // still has the old lantern while the new one loads (isFetching), and a form filled at once
            // would start with it.
            watch([lantern.data, lantern.isFetching], ([data, fetching]) => {
                if (filled.value || !data || fetching) return;
                form.name = data.name;
                form.brightness = data.brightness;
                filled.value = true;
            }, { immediate: true });
            // docs:end tanstack-vue-form
            return { lantern, form, filled };
        }

        // The same form, with a query that does not load again on focus.
        function lanternFormOnce(props: { id: number }) {
            const q = useHarborQueries();
            // docs:begin tanstack-vue-form-once
            // A query the form reads once: no reload when the window gets the focus again.
            const lantern = useQuery(() => ({
                ...q.lanterns.queries.get(props.id),
                refetchOnWindowFocus: false,
            }));
            // docs:end tanstack-vue-form-once
            const filled = ref(false);
            watch([lantern.data, lantern.isFetching], ([data, fetching]) => {
                if (!filled.value && data && !fetching) filled.value = true;
            }, { immediate: true });
            return { lantern, filled };
        }

        // #384: a list whose key carries a request, on another page.
        function kioskEditor(router: { push: (path: string) => void }) {
            const q = useHarborQueries();
            const queryClient = useQueryClient();
            // docs:begin tanstack-vue-save-page
            const save = useMutation({
                ...q.kiosks.mutations.update(),
                onSuccess: async () => {
                    // Every cached kiosk query is stale now, and none of them loads.
                    await queryClient.invalidateQueries({ queryKey: q.kiosks.keys.all(), refetchType: "none" });
                    // Then the query the list page starts with (page 1 of 20, no search) loads,
                    // which clears its stale mark; the mutation stays pending until it has.
                    await queryClient.refetchQueries({ queryKey: q.kiosks.keys.list(1, 20) });
                },
            });
            // docs:end tanstack-vue-save-page
            return { submit: () => save.mutate({ id: 1, body: { id: 1, name: "Tide" } }, { onSuccess: () => router.push("/kiosks") }) };
        }

        // The same, reloading what a filter of the test's own reaches.
        function kioskEditorReloading(router: { push: (path: string) => void }, queryKey: readonly unknown[], exact = false) {
            const q = useHarborQueries();
            const queryClient = useQueryClient();
            const save = useMutation({
                ...q.kiosks.mutations.update(),
                onSuccess: () => queryClient.refetchQueries({ queryKey, exact }),
            });
            return { submit: () => save.mutate({ id: 1, body: { id: 1, name: "Tide" } }, { onSuccess: () => router.push("/kiosks") }) };
        }

        // The order of tanstack-vue-save-page the other way round: load page 1, then mark all stale.
        function kioskEditorReversed(router: { push: (path: string) => void }) {
            const q = useHarborQueries();
            const queryClient = useQueryClient();
            const save = useMutation({
                ...q.kiosks.mutations.update(),
                onSuccess: async () => {
                    await queryClient.refetchQueries({ queryKey: q.kiosks.keys.list(1, 20) });
                    await queryClient.invalidateQueries({ queryKey: q.kiosks.keys.all(), refetchType: "none" });
                },
            });
            return { submit: () => save.mutate({ id: 1, body: { id: 1, name: "Tide" } }, { onSuccess: () => router.push("/kiosks") }) };
        }

        function lanternEditor(props: { id: number }, router: { push: (path: string) => void }, form: { name: string; brightness: number }) {
            const q = useHarborQueries();
            const queryClient = useQueryClient();
            // docs:begin tanstack-vue-save
            const save = useMutation({
                ...q.lanterns.mutations.update(),
                // The list is on this page, so its query is observed and invalidateQueries loads it
                // again. Returned, the promise keeps the mutation pending until that is done.
                onSuccess: () => queryClient.invalidateQueries({ queryKey: q.lanterns.keys.all() }),
            });

            function submit(): void {
                save.mutate({ id: props.id, body: { ...form } }, {
                    // Runs after the onSuccess above, so after the reload.
                    onSuccess: () => router.push("/lanterns"),
                });
            }
            // docs:end tanstack-vue-save
            return { save, submit };
        }

        // An editor on a page of its own: the list is on another route and not observed.
        function lanternPage(props: { id: number }, router: { push: (path: string) => void }, form: { name: string; brightness: number }) {
            const q = useHarborQueries();
            const queryClient = useQueryClient();
            // docs:begin tanstack-vue-save-route
            const save = useMutation({
                ...q.lanterns.mutations.update(),
                // The list is on another page: no component observes its query now, and
                // invalidateQueries would only mark it stale. refetchQueries loads it, observed or
                // not; returned, it keeps the mutation pending until the list has loaded again.
                onSuccess: () => queryClient.refetchQueries({ queryKey: q.lanterns.keys.list() }),
            });

            function submit(): void {
                save.mutate({ id: props.id, body: { ...form } }, {
                    // Runs after the onSuccess above: the list page starts with the new data.
                    onSuccess: () => router.push("/lanterns"),
                });
            }
            // docs:end tanstack-vue-save-route
            return { save, submit };
        }

        // The same without the return: the reload is started, not waited for.
        function lanternEditorWithoutReturn(props: { id: number }, router: { push: (path: string) => void }, form: { name: string; brightness: number }) {
            const q = useHarborQueries();
            const queryClient = useQueryClient();
            const save = useMutation({
                ...q.lanterns.mutations.update(),
                onSuccess: () => { void queryClient.invalidateQueries({ queryKey: q.lanterns.keys.all() }); },
            });
            return { submit: () => save.mutate({ id: props.id, body: { ...form } }, { onSuccess: () => router.push("/lanterns") }) };
        }

        // #391: a form that sends a secret, and forgets it once the answer is handled.
        function vaultForm(showKey: (key: VaultKey) => void) {
            const q = useHarborQueries();
            // docs:begin tanstack-vue-forget
            const unlock = useMutation({
                ...q.vaults.mutations.unlock(),
                // Out of the mutation cache as soon as no component observes the mutation.
                gcTime: 0,
            });

            function submit(passphrase: string): void {
                unlock.mutate({ id: 1, body: { passphrase } }, {
                    onSuccess: (key) => showKey(key),
                    // The answer is handled: the result of useMutation forgets variables and data,
                    // and the mutation leaves the cache.
                    onSettled: () => unlock.reset(),
                });
            }
            // docs:end tanstack-vue-forget
            return { unlock, submit };
        }

        // The same with mutateAsync.
        function vaultFormAsync() {
            const q = useHarborQueries();
            const unlock = useMutation({ ...q.vaults.mutations.unlock(), gcTime: 0 });
            async function submit(passphrase: string): Promise<VaultKey> {
                try {
                    return await unlock.mutateAsync({ id: 1, body: { passphrase } });
                } finally {
                    unlock.reset();
                }
            }
            return { unlock, submit };
        }

        // The order of the callbacks, and a reset() in those of useMutation.
        function vaultCallbacks(log: string[], resetIn: "none" | "onSuccess" | "onSettled") {
            const q = useHarborQueries();
            const unlock = useMutation({
                ...q.vaults.mutations.unlock(),
                gcTime: 0,
                onSuccess: () => { log.push("useMutation onSuccess"); if (resetIn === "onSuccess") unlock.reset(); },
                onSettled: () => { log.push("useMutation onSettled"); if (resetIn === "onSettled") unlock.reset(); },
            });
            const submit = () => unlock.mutate({ id: 1, body: { passphrase: "Tide" } }, {
                onSuccess: () => log.push("mutate onSuccess"),
                onSettled: () => log.push("mutate onSettled"),
            });
            return { unlock, submit };
        }

        // #391: a page that shows a lantern, with a query that does not outlive it.
        function lanternView(props: { id: number }) {
            const q = useHarborQueries();
            return useQuery(() => ({ ...q.lanterns.queries.get(props.id), gcTime: 0 }));
        }

        // A mutation that returns the new version of the lantern, written into its query.
        function lanternWriter() {
            const q = useHarborQueries();
            const queryClient = useQueryClient();
            // docs:begin tanstack-vue-write-answer
            const save = useMutation({
                ...q.lanterns.mutations.update(),
                // Here and not in mutate's options: this runs also when the page has been left.
                onSuccess: async (lantern) => {
                    const { queryKey } = q.lanterns.queries.get(lantern.id);
                    // A reload of the lantern under way would overwrite the answer when it arrives.
                    await queryClient.cancelQueries({ queryKey });
                    // Only into a query that exists: undefined writes nothing and creates no query.
                    queryClient.setQueryData(queryKey, (current) => (current === undefined ? undefined : lantern));
                    // The cancelled reload was due, and the answer may lack another write: load it
                    // again where a component shows it, mark it stale elsewhere.
                    await queryClient.invalidateQueries({ queryKey });
                },
            });
            // docs:end tanstack-vue-write-answer
            return save;
        }

        // The same with a write of its own: a plain setQueryData, cancel and write, or wait for a
        // reload under way and write.
        function lanternWriterWith(write: (queryClient: QueryClient, queryKey: readonly unknown[], lantern: Lantern) => Promise<void>) {
            const q = useHarborQueries();
            const queryClient = useQueryClient();
            return useMutation({
                ...q.lanterns.mutations.update(),
                onSuccess: (lantern) => write(queryClient, q.lanterns.queries.get(lantern.id).queryKey, lantern),
            });
        }

        // #390: a query function of the application's own that reads a header of the answer.
        function lanternWithClock(props: { id: number }) {
            const client = useHarborClient();
            const q = useHarborQueries();
            // docs:begin tanstack-vue-header
            // The server's clock minus this one, from the Date header of the last answer.
            const clockOffset = ref(0);
            const lantern = useQuery(() => ({
                // The generated key: the entry of q.lanterns.queries.get(props.id), so its data is
                // the body as well, and invalidating q.lanterns.keys.all() reaches it.
                queryKey: q.lanterns.keys.get(props.id),
                queryFn: async ({ signal }) => {
                    const result = await client.rest.lanterns.get(props.id, { signal });
                    const date = result.headers?.get("Date");
                    if (date) clockOffset.value = Date.parse(date) - Date.now();
                    // What ok() does: the body of the success, an ApiError for every other arm.
                    if (result.unexpected || result.status !== 200) throw new ApiError(result);
                    return result.body;
                },
            }));
            // docs:end tanstack-vue-header
            return { lantern, clockOffset };
        }

        // Type checks only: a query has no onError in TanStack Query 5.
        export function noOnError(): void {
            const q = useHarborQueries();
            // @ts-expect-error useQuery takes no onError
            useQuery({ ...q.lanterns.queries.get(1), onError: () => undefined });
        }

        async function main(): Promise<void> {
            // Without SignWeave's plugin, use<Backend>Queries() finds no client.
            try {
                createApp({}).runWithContext(() => useHarborQueries());
                console.log("no plugin: no error");
            } catch (error) {
                console.log("no plugin: " + (error as Error).message);
            }

            // What a browser has: a query retries 3 times by default.
            environmentManager.setIsServer(() => false);
            const queryClient = new QueryClient({ defaultOptions: { queries: { retryDelay: 0 } } });
            let responses = 0;
            const app = createApp({});
            app.use(HarborClientPlugin, createHarborClient({
                baseUrl: "http://harbor.test",
                onResponse: ({ response }) => {
                    responses++;
                    return response.status === 409 ? handled : undefined;
                },
            }));
            app.use(VueQueryPlugin, { queryClient });

            // The error of a query, shown by a watch.
            const shown: Error[] = [];
            status = 404;
            requests.length = 0;
            const errors = mount(app, () => lanternErrors({ id: 2 }, (error) => shown.push(error)));
            await until(() => errors.result.error.value !== null);
            await new Promise((resolve) => setTimeout(resolve, 10));
            console.log("error requests " + requests.length + " responses " + responses + " shown " + shown.length);
            await errors.result.refetch();
            await until(() => shown.length === 2);
            console.log("error again shown " + shown.length);
            errors.unmount();
            status = 409;
            const marked = mount(app, () => lanternErrors({ id: 3 }, (error) => shown.push(error)));
            await until(() => marked.result.error.value !== null);
            await new Promise((resolve) => setTimeout(resolve, 10));
            console.log("handled error " + isHandled(marked.result.error.value) + " shown " + shown.length);
            marked.unmount();
            status = 200;

            // A form filled from a query, after an invalidation.
            await queryClient.fetchQuery(app.runWithContext(() => useHarborQueries()).lanterns.queries.get(1));
            lanterns.set(1, { id: 1, name: "Signal", brightness: 5 });
            await queryClient.invalidateQueries();
            const edit = mount(app, () => lanternForm({ id: 1 }));
            const atOnce = edit.result.lantern.data.value?.name;
            await until(() => edit.result.filled.value);
            console.log("form at once " + atOnce + ", waiting " + edit.result.form.name);
            edit.unmount();
            lanterns.set(4, { id: 4, name: "Kiosk", brightness: 2 });
            const props = reactive({ id: 1 });
            const reused = mount(app, () => lanternForm(props));
            await until(() => reused.result.filled.value);
            props.id = 4;
            await new Promise((resolve) => setTimeout(resolve, 10));
            await until(() => queryClient.isFetching() === 0 && reused.result.filled.value);
            console.log("form after a new id " + reused.result.form.name);
            reused.unmount();

            // #384: a reload on focus that fails after the form is filled sets error; the data stays.
            const focused = mount(app, () => lanternForm({ id: 1 }));
            await until(() => focused.result.filled.value && !focused.result.lantern.isFetching.value);
            status = 500;
            requests.length = 0;
            started = 0;
            focusManager.setFocused(false);
            focusManager.setFocused(true);
            await until(() => started > 0);
            const startedAfterFocus = started;
            await until(() => focused.result.lantern.error.value !== null);
            await new Promise((resolve) => setTimeout(resolve, 10));
            console.log("focus after filled: started " + startedAfterFocus + " status " + focused.result.lantern.status.value + " isError " + focused.result.lantern.isError.value + " isSuccess " + focused.result.lantern.isSuccess.value + " requests " + requests.length + " filled " + focused.result.filled.value + " error " + (focused.result.lantern.error.value !== null) + " data " + focused.result.lantern.data.value?.name + " form " + focused.result.form.name);
            focused.unmount();
            // An invalidation (another mutation's onSuccess) that fails sets error the same way.
            status = 200;
            const invalidatedForm = mount(app, () => lanternForm({ id: 1 }));
            await until(() => invalidatedForm.result.filled.value && !invalidatedForm.result.lantern.isFetching.value && invalidatedForm.result.lantern.error.value === null);
            status = 500;
            requests.length = 0;
            await queryClient.invalidateQueries({ queryKey: app.runWithContext(() => useHarborQueries()).lanterns.keys.all() });
            await until(() => invalidatedForm.result.lantern.error.value !== null);
            console.log("invalidation after filled: requests " + requests.length + " filled " + invalidatedForm.result.filled.value + " error true data " + invalidatedForm.result.lantern.data.value?.name);
            invalidatedForm.unmount();
            status = 200;
            const once = mount(app, () => lanternFormOnce({ id: 1 }));
            await until(() => once.result.filled.value && !once.result.lantern.isFetching.value);
            status = 500;
            requests.length = 0;
            started = 0;
            focusManager.setFocused(false);
            focusManager.setFocused(true);
            // A request is counted when it starts; the one with the default options started within this wait.
            await new Promise((resolve) => setTimeout(resolve, 50));
            console.log("refetchOnWindowFocus false: started " + started + " fetching " + (queryClient.isFetching() > 0) + " requests " + requests.length + " error " + (once.result.lantern.error.value !== null));
            once.unmount();
            status = 200;
            focusManager.setFocused(undefined);

            // Save, load the list again, then navigate.
            const listKey = app.runWithContext(() => useHarborQueries()).lanterns.keys.list();
            const cachedList = () => (queryClient.getQueryData(listKey) as Lantern[] | undefined)?.[0]?.name;
            const idle = () => until(() => queryClient.isMutating() === 0 && queryClient.isFetching() === 0);
            const list = mount(app, () => useQuery(() => useHarborQueries().lanterns.queries.list()));
            await until(() => list.result.data.value !== undefined);
            let line = "";
            const router = (show: () => string) => ({ push: (path: string) => { line = "navigate " + path + " after " + requests.join(",") + " " + show(); } });

            requests.length = 0;
            const editor = mount(app, () => lanternEditor({ id: 1 }, router(() => "list " + list.result.data.value?.[0]?.name), { name: "Tide", brightness: 1 }));
            editor.result.submit();
            await until(() => line !== "");
            console.log("same page " + line);
            await idle();
            editor.unmount();

            line = "";
            requests.length = 0;
            const hasty = mount(app, () => lanternEditorWithoutReturn({ id: 1 }, router(() => "list " + list.result.data.value?.[0]?.name), { name: "Quay", brightness: 1 }));
            hasty.result.submit();
            await until(() => line !== "");
            console.log(line.replace("navigate /lanterns", "no return navigate"));
            await idle();
            hasty.unmount();
            list.unmount();

            // The list page has been left: its query is in the cache, with no observer.
            line = "";
            requests.length = 0;
            const invalidating = mount(app, () => lanternEditor({ id: 1 }, router(() => "cached list " + cachedList()), { name: "Crate", brightness: 1 }));
            invalidating.result.submit();
            await until(() => line !== "");
            console.log(line.replace("navigate /lanterns", "other page, invalidateQueries: navigate"));
            await idle();
            invalidating.unmount();

            line = "";
            requests.length = 0;
            const page = mount(app, () => lanternPage({ id: 1 }, router(() => "cached list " + cachedList()), { name: "Vault", brightness: 1 }));
            page.result.submit();
            await until(() => line !== "");
            console.log(line.replace("navigate /lanterns", "other page, refetchQueries: navigate"));
            await idle();
            page.unmount();

            let navigations = 0;
            const twice = mount(app, () => lanternPage({ id: 1 }, { push: () => { navigations++; } }, { name: "Notebook", brightness: 1 }));
            twice.result.submit();
            twice.result.submit();
            await idle();
            await new Promise((resolve) => setTimeout(resolve, 10));
            console.log("two calls navigated " + navigations);
            twice.unmount();

            let navigated = false;
            const gone = mount(app, () => lanternPage({ id: 1 }, { push: () => { navigated = true; } }, { name: "Crate", brightness: 1 }));
            gone.result.submit();
            gone.unmount();
            await idle();
            console.log("unmounted navigated " + navigated);

            // #384: a list with parameters. The list page has been left with three pages in the cache.
            const kq = app.runWithContext(() => useHarborQueries()).kiosks;
            const prime = async () => {
                queryClient.removeQueries({ queryKey: kq.keys.all() });
                // Loaded by a page that has been left (fetchQuery would not retry: retry false).
                for (const options of [kq.queries.list(1, 20), kq.queries.list(2, 20), kq.queries.list(1, 20, "Tide")]) {
                    const visited = mount(app, () => useQuery(() => options));
                    await until(() => visited.result.data.value !== undefined);
                    visited.unmount();
                }
                requests.length = 0;
                line = "";
            };
            const invalidated = (key: readonly unknown[]) => queryClient.getQueryState(key)?.isInvalidated;
            await prime();
            const kiosks = mount(app, () => kioskEditor(router(() => "")));
            kiosks.result.submit();
            await until(() => line !== "");
            await idle();
            await new Promise((resolve) => setTimeout(resolve, 10));
            console.log(line.replace("navigate /kiosks", "parameters: navigate").trim() + "; requests in all " + requests.length
                + "; invalidated page 1 " + invalidated(kq.keys.list(1, 20)) + ", page 2 " + invalidated(kq.keys.list(2, 20)) + ", search " + invalidated(kq.keys.list(1, 20, "Tide")));
            kiosks.unmount();

            // The other order: page 1 stays marked stale, and with a staleTime loads again on mount.
            await prime();
            const reversed = mount(app, () => kioskEditorReversed(router(() => "")));
            reversed.result.submit();
            await until(() => line !== "");
            await idle();
            console.log("reversed: invalidated page 1 " + invalidated(kq.keys.list(1, 20)));
            reversed.unmount();

            // The generated key names every parameter, search: undefined too.
            console.log("key members " + Object.keys(kq.keys.list(1, 20)[3]).join(",") + " search in key " + ("search" in kq.keys.list(1, 20)[3]));

            // What a filter reaches: it navigates after the GETs it loaded.
            const reach = async (name: string, key: readonly unknown[], exact = false) => {
                const reloading = mount(app, () => kioskEditorReloading(router(() => ""), key, exact));
                reloading.result.submit();
                await until(() => line !== "");
                console.log(line.replace("navigate /kiosks", name + ": navigate").trim());
                await idle();
                reloading.unmount();
                requests.length = 0;
                line = "";
            };
            await prime();
            await reach("generated key", kq.keys.list(1, 20));
            await reach("generated key, exact", kq.keys.list(1, 20), true);
            await reach("key without search", [...kq.keys.all(), "list", { page: 1, pageSize: 20 }]);
            await reach("every page", [...kq.keys.all(), "list"]);

            // A page that starts with list() has an entry of its own, which list(1, 20) does not
            // reach, although the server answers the same; keys.list() is no prefix either.
            await prime();
            const bare = mount(app, () => useQuery(() => kq.queries.list()));
            await until(() => bare.result.data.value !== undefined);
            bare.unmount();
            requests.length = 0;
            console.log("entries " + queryClient.getQueryCache().findAll({ queryKey: [...kq.keys.all(), "list"] }).length);
            await reach("keys.list()", kq.keys.list());
            queryClient.removeQueries({ queryKey: kq.keys.all() });
            const bareOnly = mount(app, () => useQuery(() => kq.queries.list()));
            await until(() => bareOnly.result.data.value !== undefined);
            bareOnly.unmount();
            requests.length = 0;
            await reach("only list() cached, keys.list(1, 20)", kq.keys.list(1, 20));

            // An object from the query is in the key as it was given, and matched member by member.
            const filtered = mount(app, () => useQuery(() => kq.queries.filtered({ name: "Tide", open: true }, 1)));
            await until(() => filtered.result.data.value !== undefined);
            filtered.unmount();
            requests.length = 0;
            console.log("filtered key " + JSON.stringify(kq.keys.filtered({ open: true }, 1)[3]));
            await reach("fewer members of the object", kq.keys.filtered({ open: true }, 1));

            // Reloading every cached page: one that fails holds the mutation pending through its retries.
            await prime();
            failingSearch = "Tide";
            const everything = mount(app, () => kioskEditorReloading(router(() => ""), kq.keys.all()));
            everything.result.submit();
            await until(() => line !== "");
            console.log("everything: navigate after " + requests.filter((request) => request.includes("search=Tide")).length + " requests of the failing page, " + requests.length + " in all");
            await idle();
            everything.unmount();
            failingSearch = "none";

            // #391: what a mutation keeps. Its key, to find it in the mutation cache.
            const vq = app.runWithContext(() => useHarborQueries()).vaults;
            const kept = () => queryClient.getMutationCache().findAll({ mutationKey: vq.mutations.unlock().mutationKey });
            const describeKept = () => kept().map((mutation) => JSON.stringify(mutation.state.variables) + " " + JSON.stringify(mutation.state.data) + " gcTime " + mutation.gcTime).join(", ") || "nothing";
            // Without gcTime and reset(): while the component observes the mutation, it keeps both in
            // its result and in the cache, longer than its gcTime; that counts from the unmount.
            const plain = mount(app, () => useMutation({ ...vq.mutations.unlock(), gcTime: 20 }));
            await plain.result.mutateAsync({ id: 1, body: { passphrase: "Beacon" } });
            await new Promise((resolve) => setTimeout(resolve, 60));
            console.log("kept while observed: result " + JSON.stringify(plain.result.variables.value) + " " + JSON.stringify(plain.result.data.value) + "; cache " + describeKept());
            plain.unmount();
            const atUnmount = kept().length;
            await new Promise((resolve) => setTimeout(resolve, 40));
            console.log("unmounted: cache at once " + atUnmount + ", after its gcTime " + kept().length);
            const defaults = mount(app, () => useMutation(vq.mutations.unlock()));
            await defaults.result.mutateAsync({ id: 1, body: { passphrase: "Signal" } });
            console.log("default: cache " + describeKept());
            // reset() without gcTime 0: the result forgets, the cache keeps them for the gcTime.
            defaults.result.reset();
            console.log("reset only: result " + JSON.stringify(defaults.result.variables.value) + "; cache " + describeKept());
            defaults.unmount();
            queryClient.getMutationCache().clear();
            // gcTime 0 without reset(): kept while observed, until the next mutate starts.
            const zero = mount(app, () => useMutation({ ...vq.mutations.unlock(), gcTime: 0 }));
            await zero.result.mutateAsync({ id: 1, body: { passphrase: "Crate" } });
            await new Promise((resolve) => setTimeout(resolve, 20));
            const zeroBefore = describeKept();
            await zero.result.mutateAsync({ id: 1, body: { passphrase: "Jetty" } });
            await new Promise((resolve) => setTimeout(resolve, 5));
            console.log("gcTime 0 only: observed " + zeroBefore + "; after the next mutate " + describeKept());
            zero.unmount();
            await new Promise((resolve) => setTimeout(resolve, 5));
            queryClient.getMutationCache().clear();
            // gcTime 0 and reset() in mutate's onSettled.
            const shownKeys: string[] = [];
            const vault = mount(app, () => vaultForm((key) => shownKeys.push(key.key)));
            vault.result.submit("Tide");
            await until(() => shownKeys.length === 1 && vault.result.unlock.status.value === "idle");
            await new Promise((resolve) => setTimeout(resolve, 5));
            console.log("forget: shown " + shownKeys.join() + "; result " + vault.result.unlock.status.value + " " + JSON.stringify(vault.result.unlock.variables.value) + " " + JSON.stringify(vault.result.unlock.data.value) + "; cache " + describeKept());
            // Left before the answer: mutate's onSettled does not run, and gcTime 0 drops it all the same.
            vault.result.submit("Quay");
            vault.unmount();
            await idle();
            await new Promise((resolve) => setTimeout(resolve, 5));
            console.log("forget, left before the answer: shown " + shownKeys.join() + "; cache " + describeKept());
            const vaultAsync = mount(app, () => vaultFormAsync());
            const key = await vaultAsync.result.submit("Dock");
            await new Promise((resolve) => setTimeout(resolve, 5));
            console.log("mutateAsync, reset in finally: " + key.key + "; result " + JSON.stringify(vaultAsync.result.unlock.variables.value) + "; cache " + describeKept());
            vaultAsync.unmount();
            // The order of the callbacks, and reset() in those of useMutation.
            for (const resetIn of ["none", "onSuccess", "onSettled"] as const) {
                const log: string[] = [];
                const callbacks = mount(app, () => vaultCallbacks(log, resetIn));
                callbacks.result.submit();
                await idle();
                await new Promise((resolve) => setTimeout(resolve, 5));
                console.log("reset in useMutation " + resetIn + ": " + log.join(" > ") + "; status " + callbacks.result.unlock.status.value);
                if (resetIn !== "none") {
                    const answer = await callbacks.result.unlock.mutateAsync({ id: 1, body: { passphrase: "Pier" } });
                    console.log("  mutateAsync resolves " + answer.key);
                }
                callbacks.unmount();
            }
            queryClient.getMutationCache().clear();

            // #391: writing an answer into a query. A page with a query that does not outlive it.
            lanterns.set(1, { id: 1, name: "Beacon", brightness: 3 });
            const lq = app.runWithContext(() => useHarborQueries()).lanterns;
            const lanternKey = lq.queries.get(1).queryKey;
            const cached = () => {
                const query = queryClient.getQueryCache().find({ queryKey: lanternKey, exact: true });
                return query === undefined ? "no query" : JSON.stringify(query.state.data) + " gcTime " + query.gcTime + " invalidated " + query.state.isInvalidated;
            };
            queryClient.removeQueries({ queryKey: lq.keys.all() });
            // The page is left before the answer: useMutation's onSuccess runs, mutate's does not.
            let wroteBy = "";
            const plainWriter = mount(app, () => lanternWriterWith(async (client, queryKey, lantern) => { client.setQueryData(queryKey, lantern); }));
            const view = mount(app, () => lanternView({ id: 1 }));
            await until(() => view.result.data.value !== undefined);
            plainWriter.result.mutate({ id: 1, body: { name: "Signal", brightness: 3 } }, { onSuccess: () => { wroteBy = "mutate"; } });
            view.unmount();
            plainWriter.unmount();
            await idle();
            await new Promise((resolve) => setTimeout(resolve, 5));
            console.log("left, plain setQueryData: mutate onSuccess " + (wroteBy !== "") + "; " + cached());
            queryClient.removeQueries({ queryKey: lq.keys.all() });
            const writer = mount(app, () => lanternWriter());
            const view2 = mount(app, () => lanternView({ id: 1 }));
            await until(() => view2.result.data.value !== undefined);
            writer.result.mutate({ id: 1, body: { name: "Tide", brightness: 3 } });
            view2.unmount();
            await idle();
            await new Promise((resolve) => setTimeout(resolve, 5));
            console.log("left, written into an existing query only: " + cached());
            writer.unmount();

            // A reload under way. Order A: it reads the lantern before the mutation writes it.
            // Order B: the mutation writes first, another write follows, and the reload reads both.
            const race = async (name: string, order: "A" | "B", observed: boolean, save: () => { mutate: (variables: { id: number; body: { name: string; brightness: number } }) => void }) => {
                queryClient.removeQueries({ queryKey: lq.keys.all() });
                lanterns.set(1, { id: 1, name: "Beacon", brightness: 3 });
                const page = mount(app, () => useQuery(() => lq.queries.get(1)));
                await until(() => page.result.data.value !== undefined && !page.result.isFetching.value);
                if (!observed) page.unmount();
                const editor = mount(app, save);
                let releaseGet = () => {};
                let releasePut = () => {};
                if (order === "A") {
                    holds.GET = new Promise<void>((resolve) => { releaseGet = resolve; });
                    lanterns.set(1, { id: 1, name: "Beacon", brightness: 5 });
                    void queryClient.invalidateQueries({ queryKey: lq.keys.all(), refetchType: "all" });
                    await until(() => holds.GET === undefined);
                    requests.length = 0;
                    gets = 0;
                    editor.result.mutate({ id: 1, body: { name: "Tide", brightness: 5 } });
                    await until(() => requests.length > 0);
                } else {
                    holds.PUT = new Promise<void>((resolve) => { releasePut = resolve; });
                    editor.result.mutate({ id: 1, body: { name: "Tide", brightness: 3 } });
                    await until(() => holds.PUT === undefined);
                    lanterns.set(1, { id: 1, name: "Tide", brightness: 5 });
                    holds.GET = new Promise<void>((resolve) => { releaseGet = resolve; });
                    void queryClient.invalidateQueries({ queryKey: lq.keys.all(), refetchType: "all" });
                    await until(() => holds.GET === undefined);
                    requests.length = 0;
                    gets = 0;
                    releasePut();
                    await until(() => requests.length > 0);
                }
                // The answer has arrived; the reload under way is answered a moment later.
                await new Promise((resolve) => setTimeout(resolve, 20));
                releaseGet();
                await idle();
                await new Promise((resolve) => setTimeout(resolve, 20));
                const query = queryClient.getQueryCache().find({ queryKey: lanternKey, exact: true })!;
                console.log("order " + order + (observed ? "" : ", not observed") + ", " + name + ": " + JSON.stringify(query.state.data) + " invalidated " + query.state.isInvalidated + "; GETs sent after the answer " + gets);
                editor.unmount();
                if (observed) page.unmount();
            };
            const writing = (write: (client: QueryClient, queryKey: readonly unknown[], lantern: Lantern) => Promise<void>) => () => lanternWriterWith(write);
            const plainWrite = writing(async (client, queryKey, lantern) => { client.setQueryData(queryKey, (current: Lantern | undefined) => (current === undefined ? undefined : lantern)); });
            let afterCancel = "";
            const cancelWrite = writing(async (client, queryKey, lantern) => {
                await client.cancelQueries({ queryKey });
                const state = client.getQueryState(queryKey)!;
                afterCancel = JSON.stringify(state.data) + " " + state.fetchStatus + " invalidated " + state.isInvalidated;
                client.setQueryData(queryKey, (current: Lantern | undefined) => (current === undefined ? undefined : lantern));
            });
            const waitWrite = writing(async (client, queryKey, lantern) => {
                await client.refetchQueries({ queryKey, fetchStatus: "fetching" }, { cancelRefetch: false });
                client.setQueryData(queryKey, (current: Lantern | undefined) => (current === undefined ? undefined : lantern));
            });
            await race("plain write", "A", true, plainWrite);
            await race("cancel and write", "A", true, cancelWrite);
            console.log("  after cancelQueries: " + afterCancel);
            await race("cancel and write", "B", true, cancelWrite);
            await race("wait for the reload and write", "B", true, waitWrite);
            await race("the example", "A", true, () => lanternWriter());
            await race("the example", "B", true, () => lanternWriter());
            await race("the example", "A", false, () => lanternWriter());
            await race("the example", "B", false, () => lanternWriter());

            // Who waits on the cancelled reload gets the old data, before the new reload.
            queryClient.removeQueries({ queryKey: lq.keys.all() });
            lanterns.set(1, { id: 1, name: "Beacon", brightness: 3 });
            const showing = mount(app, () => useQuery(() => lq.queries.get(1)));
            await until(() => showing.result.data.value !== undefined && !showing.result.isFetching.value);
            const waiter = mount(app, () => lanternWriter());
            let releaseWaited = () => {};
            holds.GET = new Promise<void>((resolve) => { releaseWaited = resolve; });
            lanterns.set(1, { id: 1, name: "Beacon", brightness: 5 });
            void queryClient.invalidateQueries({ queryKey: lq.keys.all() });
            await until(() => holds.GET === undefined);
            const waiting = [
                queryClient.fetchQuery(lq.queries.get(1)),
                queryClient.ensureQueryData(lq.queries.get(1)),
                queryClient.refetchQueries({ queryKey: lanternKey }, { cancelRefetch: false }).then(() => queryClient.getQueryData(lanternKey)),
            ].map((promise) => promise.then((data) => JSON.stringify(data), (error: unknown) => "failed " + String(error)));
            waiter.result.mutate({ id: 1, body: { name: "Tide", brightness: 5 } });
            const waited = await Promise.all(waiting);
            releaseWaited();
            await idle();
            await new Promise((resolve) => setTimeout(resolve, 20));
            console.log("waiting on the reload: " + waited.join(", ") + "; then " + cached());
            waiter.unmount();
            showing.unmount();

            // A query that invalidateQueries does not load: enabled false, or staleTime "static".
            for (const [name, extra] of [["enabled false", { enabled: false }], ["static", { staleTime: "static" as const }]] as const) {
                queryClient.removeQueries({ queryKey: lq.keys.all() });
                lanterns.set(1, { id: 1, name: "Beacon", brightness: 3 });
                await queryClient.prefetchQuery(lq.queries.get(1));
                const keptView = mount(app, () => useQuery(() => ({ ...lq.queries.get(1), ...extra })));
                const keptWriter = mount(app, () => lanternWriter());
                lanterns.set(1, { id: 1, name: "Beacon", brightness: 5 });
                gets = 0;
                keptWriter.result.mutate({ id: 1, body: { name: "Tide", brightness: 3 } });
                await idle();
                await new Promise((resolve) => setTimeout(resolve, 20));
                console.log(name + ": " + cached() + "; GETs " + gets);
                keptWriter.unmount();
                keptView.unmount();
            }

            // #390: a header of the answer, read in a query function of the application's own.
            serverAhead = 60_000;
            // Nothing cached: the data comes from the answer that has the header.
            queryClient.removeQueries({ queryKey: app.runWithContext(() => useHarborQueries()).lanterns.keys.all() });
            const clock = mount(app, () => lanternWithClock({ id: 1 }));
            await until(() => clock.result.lantern.data.value !== undefined);
            const offset = clock.result.clockOffset.value;
            // The generated query's key names the entry the query function filled: one entry, with the body.
            const generated = app.runWithContext(() => useHarborQueries()).lanterns.queries.get(1).queryKey;
            const sameEntry = queryClient.getQueryCache().findAll({ queryKey: generated, exact: true }).length === 1 && queryClient.getQueryData(generated)?.id === 1;
            console.log("clock offset about 60 s " + (Math.abs(offset - 60_000) < 2_000) + ", data " + clock.result.lantern.data.value?.id + ", same entry " + sameEntry);
            clock.unmount();
            serverAhead = 0;

            // #390: what the guide warns of, an arm returned as the data of a query.
            const harbor = app.runWithContext(() => useHarborClient());
            const armKey = ["harbor", "arm", 1] as const;
            const armQuery = { queryKey: armKey, queryFn: () => harbor.rest.lanterns.get(1) };
            await queryClient.fetchQuery(armQuery);
            const first = queryClient.getQueryData<Awaited<ReturnType<typeof harbor.rest.lanterns.get>>>(armKey);
            const firstDate = first?.headers?.get("Date");
            serverAhead = 3_600_000;
            await queryClient.fetchQuery(armQuery);
            const equal = queryClient.getQueryData<Awaited<ReturnType<typeof harbor.rest.lanterns.get>>>(armKey);
            lanterns.set(1, { id: 1, name: "Jetty", brightness: 9 });
            await queryClient.fetchQuery(armQuery);
            const changed = queryClient.getQueryData<Awaited<ReturnType<typeof harbor.rest.lanterns.get>>>(armKey);
            console.log("arm as data: equal answer keeps the first " + (equal === first) + ", first date " + (firstDate !== undefined && equal?.headers?.get("Date") === firstDate)
                + ", changed answer headers undefined " + (changed !== undefined && changed !== first && changed.headers === undefined));
            serverAhead = 0;

            queryClient.clear();
        }

        main().catch((error) => { console.log("failed " + String(error)); throw error; });
        """;
}
