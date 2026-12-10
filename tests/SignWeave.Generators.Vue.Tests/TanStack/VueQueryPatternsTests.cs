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
/// list with parameters before a navigation.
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
            ];
        Assert.Equal(string.Join("\n", expected), string.Join("\n", output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)));
    }

    private const string Script = """
        import { QueryClient, VueQueryPlugin, environmentManager, focusManager, useMutation, useQuery, useQueryClient } from "@tanstack/vue-query";
        import { createApp, effectScope, reactive, ref, watch, type App } from "vue";
        import { createHarborClient, handled, isHandled, useHarborQueries } from "./client";
        import { HarborClientPlugin } from "./composables/useHarborClient";
        import type { Lantern } from "./schema";

        // The server: lanterns a test changes, and the requests it has answered.
        const lanterns = new Map<number, Lantern>([[1, { id: 1, name: "Beacon", brightness: 3 }]]);
        const requests: string[] = [];
        let status = 200;
        // The kiosk list answers 500 for this search.
        let failingSearch: string | null = "none";
        // Requests sent, counted when they start.
        let started = 0;
        globalThis.fetch = async (input: RequestInfo | URL, init?: RequestInit): Promise<Response> => {
            const url = new URL(String(input));
            const method = init?.method ?? "GET";
            started++;
            await new Promise((resolve) => setTimeout(resolve, 5));
            // Logged when it is answered.
            requests.push(method + " " + url.pathname + url.search);
            const json = (code: number, body: unknown) => new Response(JSON.stringify(body), { status: code, headers: { "Content-Type": "application/json" } });
            if (url.pathname.startsWith("/kiosks")) {
                if (method === "PUT") return json(200, JSON.parse(String(init?.body)));
                if (url.searchParams.get("search") === failingSearch) return json(500, { title: "down" });
                return json(200, [{ id: 1, name: "Kiosk" + url.search }]);
            }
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

            queryClient.clear();
        }

        main().catch((error) => { console.log("failed " + String(error)); throw error; });
        """;
}
