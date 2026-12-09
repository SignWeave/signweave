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
/// the data again before it navigates.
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
            ];
        Assert.Equal(string.Join("\n", expected), string.Join("\n", output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)));
    }

    private const string Script = """
        import { QueryClient, VueQueryPlugin, environmentManager, useMutation, useQuery, useQueryClient } from "@tanstack/vue-query";
        import { createApp, effectScope, reactive, ref, watch, type App } from "vue";
        import { createHarborClient, handled, isHandled, useHarborQueries } from "./client";
        import { HarborClientPlugin } from "./composables/useHarborClient";
        import type { Lantern } from "./schema";

        // The server: lanterns a test changes, and the requests it has answered.
        const lanterns = new Map<number, Lantern>([[1, { id: 1, name: "Beacon", brightness: 3 }]]);
        const requests: string[] = [];
        let status = 200;
        globalThis.fetch = async (input: RequestInfo | URL, init?: RequestInit): Promise<Response> => {
            const url = new URL(String(input));
            const method = init?.method ?? "GET";
            await new Promise((resolve) => setTimeout(resolve, 5));
            // Logged when it is answered.
            requests.push(method + " " + url.pathname);
            const json = (code: number, body: unknown) => new Response(JSON.stringify(body), { status: code, headers: { "Content-Type": "application/json" } });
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

            queryClient.clear();
        }

        main().catch((error) => { console.log("failed " + String(error)); throw error; });
        """;
}
