[Documentation](README.md) › Getting started

# Getting started

From an ASP.NET Core backend to the first typed call. The steps are the same for every target up to the point where you use the client: [TypeScript](#typescript), [Vue](#vue), [React](#react) or [.NET](#net).

## What you need

- An ASP.NET Core backend with controllers, hubs or both, that builds.
- The **.NET 10 SDK**: SignWeave's tool and its build task run on .NET 10.
- For a TypeScript, Vue or React client: your frontend project, with `vue` 3.3 or later for the Vue target, or `react` 18 or later for the React target. The generated code needs one more package, `@microsoft/signalr`, and only when the backend has hubs. Install it in the frontend then (`npm install @microsoft/signalr`): the entry point `client.ts` imports it and does not compile without it, also where you only make REST calls. With `tanstackQuery: true`, which is off by default, the Vue and React output needs TanStack Query as well ([Adapters at a glance](reference/generated-output.md#adapters-at-a-glance)).

The TypeScript and .NET examples on this page are written against a small backend, the project `Notebook`, with the controller below. The Vue, React and Blazor examples are from the sample frontends, whose backend is the project `SampleBackend`.

<!-- snippet: tests/SignWeave.Docs.Tests/Backend/Notebook.cs#status-controller -->
```csharp
[ApiController, Route("status")]
public sealed class StatusController(NoteStore notes) : ControllerBase
{
    [HttpGet]
    public ActionResult<ServiceStatus> Get() => new ServiceStatus("1.4.0", notes.Count);
}
```

## 1. Get the packages

The packages are on nuget.org, so there is no package source to add. Install the command-line tool. SignWeave 1.0.0-beta.3 is a pre-release, which `dotnet tool install` finds only with `--version` or `--prerelease`:

```bash
dotnet tool install -g SignWeave.Cli --version 1.0.0-beta.3
```

The other packages, and what to do where a repository restricts its package sources, are in [Getting the packages](reference/cli-and-msbuild.md#getting-the-packages).

To generate as part of `dotnet build` instead ([MSBuild](reference/cli-and-msbuild.md#msbuild-signweavebuild)), a template creates a project that does it, in place of the command of step 2. It generates the client whenever it is built, and again only when the backend or the configuration changed:

```bash
dotnet new install SignWeave.Templates@1.0.0-beta.3
dotnet new signweave-client -o Backend.Client --backend ../Backend/Backend.csproj --target typescript --out ../frontend/src/generated
dotnet build path/to/Backend.csproj
dotnet build Backend.Client
```

`--backend` and `--out` are relative to the new project's folder. The options are in [Creating the project with `dotnet new`](reference/cli-and-msbuild.md#creating-the-project-with-dotnet-new).

## 2. Generate

Restore the backend once (`dotnet restore`, or a build, which restores), then generate the client into your frontend or next to your application:

```bash
dotnet build path/to/Backend.csproj
signweave generate --project path/to/Backend.csproj --target typescript --out path/to/frontend/src/generated
```

`--target` is the adapter: `typescript`, `vue`, `react` or `dotnet`. The run prints the files it wrote, and a warning for everything in the backend it could not describe exactly ([diagnostics](diagnostics.md)).

Run the command again whenever the backend changes. A change that breaks a caller is then a compile error in the client's project. Whether to commit the generated files is up to you; [Gate CI](guides/ci.md) shows how to check either way.

## 3. Use the client

### TypeScript

The output is plain TypeScript: `schema.ts` with the types, `rest-client.ts` with one client per controller, `hub-client.ts` with one per hub, a small runtime, and `client.ts`, the entry point over all of them ([generated output](reference/generated-output.md)). Where the backend has hubs, install `@microsoft/signalr` in the frontend first ([What you need](#what-you-need)).

The files import each other without a file extension, as a bundler resolves them, so set `"moduleResolution": "bundler"` in `tsconfig.json`; a project created with Vite has it already. With `node16` or `nodenext` they compile only as CommonJS, not in an ES module project. `lib` needs `ES2019` or later and `DOM`. All of this holds for Vue and React as well.

The way in is `create<Backend>Client`, named after the backend project. Create it once for the application, with the backend's base URL and later your token; it has one client per controller under `rest` and one shared connection per hub under `hubs`:

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/typescript/entry.ts#entry-first-call -->
```ts
import { createNotebookClient, ok } from "./generated/client";

export async function showStatusOnce(baseUrl: string): Promise<string> {
    const client = createNotebookClient({ baseUrl });    // one per application
    const status = await ok(client.rest.status.get());   // ServiceStatus
    return `Version ${status.version}, ${status.notes} notes`;
}
```

Its options and the hubs are in [The TypeScript entry point](reference/typescript-client.md). Where the backend has hubs, `client.ts` imports `@microsoft/signalr`, so the entry point brings SignalR into the bundle even for REST calls only; the per-controller clients below do not. Underneath, each REST client sends its requests through an HTTP adapter. `createHttpAdapter` is the one SignWeave generates, built on `fetch`, and the entry point creates one for all its clients; a client can also be created on an adapter of its own:

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/typescript/first-call.ts#first-call -->
```ts
import { createHttpAdapter } from "./generated/runtime/http-client";
import { ApiError, ok } from "./generated/runtime/http-adapter";
import { createStatusClient } from "./generated/rest-client";

export async function showStatus(baseUrl: string): Promise<string> {
    const adapter = createHttpAdapter({ baseUrl });
    const status = createStatusClient(adapter);

    try {
        const current = await ok(status.get());          // ServiceStatus, or an ApiError
        return `Version ${current.version}, ${current.notes} notes`;
    } catch (e) {
        if (e instanceof ApiError) return `The backend answered ${e.status}`;
        throw e;                                         // mostly no response: the network, an abort
    }
}
```

- `status.get()` is typed from the action: it takes no arguments, and its result has a 200 arm with a `ServiceStatus`.
- Every method returns a result with the status, and does not throw for a status. `ok()` takes that result apart: it gives the body of a success and throws an `ApiError` for any other status. To branch on the statuses yourself, see [Call an endpoint and handle its response arms](guides/responses.md).
- `baseUrl` is `""` for the page's own origin, or the address of the backend.

**A browser frontend on another origin than the backend** (`localhost:5173` against `localhost:5080` in development, two hosts in production) is refused by the browser unless one of two things is set up. Either the backend allows the frontend's origin with a CORS policy (`AddCors`, `UseCors`; with `WithExposedHeaders("Content-Disposition")` if downloads should have their file name, and with the headers of your `[FromHeader]` parameters among the allowed ones, see [Header parameters](reference/routes-and-url-values.md#header-parameters-fromheader)), or the frontend's dev server or reverse proxy forwards the API paths to the backend, so that the page and the API share an origin and `baseUrl` stays `""`. The sample frontends use a Vite proxy ([`vite.config.ts`](https://github.com/SignWeave/signweave/blob/main/samples/frontends/vue/vite.config.ts)), the Blazor sample uses CORS ([`Program.cs`](https://github.com/SignWeave/signweave/blob/main/samples/SampleBackend/Program.cs)). This holds for Vue and React as well.

### Vue

Generate with `--target vue`. The output is the TypeScript client plus, under `composables/`, a plugin that provides the entry point to the application and one composable per controller and per hub. The names follow the backend project. In the sample shown here that is `SampleBackend`; for a project `Notebook` they are `createNotebookClient`, `NotebookClientPlugin` and `useNotebookClient`.

Create the client once and install it with the plugin:

<!-- snippet: samples/frontends/vue/src/main.ts#vue-entry -->
```ts
import { createApp } from "vue";
import { createSampleBackendClient } from "./generated/client";
import { SampleBackendClientPlugin } from "./generated/composables/useSampleBackendClient";
import App from "./App.vue";
import router from "./router";
import "./styles.css";

const app = createApp(App).use(router);
// One client for the application, on the page's own origin (the dev server proxies to the
// backend). The composables take it when they are called without an adapter or a URL.
app.use(SampleBackendClientPlugin, createSampleBackendClient({ baseUrl: "" }));
```

Then mount the application with `app.mount("#app")`. (The sample installs TanStack Query's plugin in between, for its orders page; see [Use TanStack Query](guides/tanstack-query.md).)

In a component, `useSampleBackendClient()` gives you that client. This is how the sample's first page, a component in `src/views/`, loads its list:

<!-- snippet: samples/frontends/vue/src/views/Restaurants.vue#vue-first-call -->
```ts
import { inject, onMounted, ref, type Ref } from "vue";
import { ok, useSampleBackendClient } from "../generated/composables/useSampleBackendClient";
import type { RestaurantSummary } from "../generated/schema";

// The client that main.ts provides: rest has one client per controller.
const { rest } = useSampleBackendClient();

const lastError = inject<Ref<string | null>>("lastError")!;    // what the sample's error toast shows
const restaurants = ref<RestaurantSummary[]>([]);
const loading = ref(true);

onMounted(async () => {
    try {
        // ok(): the body of the 200, or an ApiError for any other answer.
        const page = await ok(rest.restaurants.list({ pageSize: 10 }));      // Page<RestaurantSummary>
        restaurants.value = page.items;
        if (page.nextCursor) {
            console.log("[restaurants] nextCursor:", page.nextCursor, "(ignored in v1)");
        }
    } catch (err) {
        lastError.value = `Failed to load restaurants: ${String(err)}`;
    } finally {
        loading.value = false;
    }
});
```

- `useSampleBackendClient()` returns the object that `createSampleBackendClient` created: `rest` with one client per controller, `hubs` with one shared connection per hub, `adapter`, `sessionChanged()`, to call where a user signs in or out ([When the session changes](guides/authentication.md#when-the-session-changes)), and `stop()`, which stops every hub connection. The clients are the ones the TypeScript target generates, so everything in the guides about calling a method holds for them.
- The type of `page` comes from the call: the action declares a page of restaurants, so nothing has to be annotated.
- `{ pageSize: 10 }` names the query value it sets. Query and header values are always one object, in every target that generates TypeScript ([The parameters of a method](reference/typescript-client.md#the-parameters-of-a-method)).
- `ok` comes from the same module. It gives the body of the 200, or throws an `ApiError` for any other answer ([The value or an error](guides/responses.md#the-value-or-an-error)).
- `useSampleBackendClient()` throws when no client is provided. `provideSampleBackendClient(client)` provides one in a component's `setup()` instead of the whole application. Code outside a component, such as a Pinia store's action, cannot inject it: pass the client in, or import it from the module that creates it ([outside a component](reference/typescript-client.md#vue)). With Vue 3.5 or later, `app.unmount()` stops the hub connections of the client the plugin installed; with an older Vue, call `client.stop()` after it. A client provided with `provideSampleBackendClient(client)` is not stopped for you: call its `stop()`.
- Hubs: `useOrderTrackingHub()` follows the provided client's shared connection; see [Subscribe to a hub](guides/hubs.md).

There are further ways to get the client of one controller:

- **The composable of the controller:** `const { client } = useRestaurantsClient()`, from `composables/useRestaurantsClient.ts`, gives `rest.restaurants` of the provided client. `client` is a `Ref`, so a call in the script goes through `.value`: `client.value.list({ pageSize: 10 })`. The sample's page of one restaurant calls its client this way.
- **An adapter of your own:** `useRestaurantsClient({ adapter })` creates a client on that adapter, without the plugin. It is a `Ref` as well.
- **The factory:** a project that creates its clients elsewhere, in stores for example, can call `createRestaurantsClient(adapter)` from `rest-client.ts` itself and switch the REST composables off ([`restWrappers`](reference/configuration.md#vue-and-react)).

These snippets are from the Vue sample, [`samples/frontends/vue`](https://github.com/SignWeave/signweave/blob/main/samples/frontends/vue/README.md).

### React

Generate with `--target react`. The output is the TypeScript client plus, under `hooks/`, a provider of the entry point and one hook per controller and per hub. The names follow the backend project. In the sample shown here that is `SampleBackend`; for a project `Notebook` they are `createNotebookClient`, `NotebookClientProvider` and `useNotebookClient`.

Create the client once, outside your components, and render the application inside its provider:

<!-- snippet: samples/frontends/react/src/main.tsx#react-entry -->
```tsx
import { createSampleBackendClient } from "./generated/client";
import { SampleBackendClientProvider } from "./generated/hooks/useSampleBackendClient";

// One client for the application, on the page's own origin (the dev server proxies to the
// backend), created once and not in a render. The hooks take it when they are called without an
// adapter or a URL.
const client = createSampleBackendClient({ baseUrl: "" });

createRoot(document.getElementById("root")!).render(
    <StrictMode>
        <SampleBackendClientProvider client={client}>
            <HashRouter>
                <App />
            </HashRouter>
        </SampleBackendClientProvider>
    </StrictMode>
);
```

In a component, the hook of a controller returns its client, the one of the provided entry point:

<!-- snippet: samples/frontends/react/src/pages/Restaurants.tsx#react-call -->
```tsx
const client = useRestaurantsClient();
const [restaurants, setRestaurants] = useState<RestaurantSummary[]>([]);
const [loading, setLoading] = useState(true);
const navigate = useNavigate();

useEffect(() => {
    // ok(): the body of the 200, or an ApiError for any other answer.
    ok(client.list({ pageSize: 20 }))
        .then(p => setRestaurants(p.items))
        .finally(() => setLoading(false));
}, [client]);
```

- The hook returns the same client the TypeScript target generates (`rest.restaurants` of the provided entry point), so everything in the guides about calling a method holds for it.
- `ok` comes from the entry hook: `import { ok } from "../generated/hooks/useSampleBackendClient"`. It gives the body of the 200, or throws an `ApiError` for any other answer.
- `useSampleBackendClient()` returns the provided entry point itself; it throws outside the provider. `useRestaurantsClient(adapter)` still creates a client on an adapter of its own, memoised on it, without a provider.
- Hubs: `useOrderTrackingHub()` follows the provided client's shared connection; see [Subscribe to a hub](guides/hubs.md).

These snippets are from the React sample, [`samples/frontends/react`](https://github.com/SignWeave/signweave/blob/main/samples/frontends/react/README.md).

### .NET

Generate with `--target dotnet`, into a folder of its own, outside the folders of the backend and of the application. A project compiles every `.cs` file below its folder, so a client inside one of them has to be excluded in the project file there (`<Compile Remove="generated/**" />` for a folder `generated`, as in the Blazor sample):

```bash
signweave generate --project path/to/Backend.csproj --target dotnet --out path/to/Backend.Client
dotnet add path/to/App.csproj reference path/to/Backend.Client/Backend.Client.csproj
```

If you created a project with the template instead (step 1), do not reference that project: it compiles nothing itself. Reference the class library it generates, by default `generated/Backend.Client.csproj` under its folder. Give the template's project another name than the client, such as `-o Backend.Client.Generator`, so that the two are not both called `Backend.Client`.

The output is a class library for `netstandard2.0`, `net8.0` and `net10.0`, named `<Backend>.Client` after the backend project (a `_` stands for what a namespace cannot have); that is also its root namespace. The backend of the examples is the project `Notebook`, so the client is `Notebook.Client`. Its types are in these namespaces:

| Namespace | What is in it |
|---|---|
| `Notebook.Client` | The façade, `NotebookClient` and `INotebookClient`; `EnsureSuccess()`, `ApiException`, `ApiProblem` and `ApiResult`, the base of every result; where the backend has downloads or uploads, `FileResponse` or `FileUpload`. |
| `Notebook.Client.Extensions` | `AddNotebookClient`, for dependency injection. |
| `Notebook.Client.Options` | `NotebookClientOptions`. |
| `Notebook.Client.Contracts` | The types of the backend, such as `ServiceStatus`. |
| `Notebook.Client.Rest` | The REST clients and the result records, such as `NotesGetResult`. |
| `Notebook.Client.Hubs` | The hub clients. |

The snippets below are from one file with these `using` lines (`System`, `System.Net.Http` and `System.Threading.Tasks` come from the implicit usings of an SDK project):

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/dotnet/Setup.cs#setup-usings -->
```csharp
using Microsoft.Extensions.DependencyInjection;
using Notebook.Client;
using Notebook.Client.Extensions;
using Notebook.Client.Options;
using Notebook.Client.Rest;
```

The way in is one façade, `NotebookClient`. Register it once:

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/dotnet/Setup.cs#register-client -->
```csharp
public static IServiceCollection AddNotebook(IServiceCollection services, Uri backend)
    => services.AddNotebookClient(options =>
    {
        options.BaseAddress = backend;                     // e.g. new Uri("https://api.example.com/")
    });
```

`AddNotebookClient` registers the façade as a singleton, as `NotebookClient` and as `INotebookClient`. Without dependency injection, create it yourself:

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/dotnet/Setup.cs#create-client -->
```csharp
public static NotebookClient CreateClient(Uri backend)
    => new(new NotebookClientOptions { BaseAddress = backend });   // dispose it when you are done
```

Then call the backend through it:

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/dotnet/Setup.cs#first-call -->
```csharp
public static async Task<string> ShowStatusAsync(INotebookClient client)
{
    try
    {
        var status = await client.Rest.Status.GetAsync().EnsureSuccess();   // ServiceStatus
        return $"Version {status.Version}, {status.Notes} notes";
    }
    catch (ApiException e)                                          // an HttpRequestException
    {
        return $"The backend answered {e.Status}";                  // not the success of the call
    }
}
```

- `client.Rest` has one client per controller, `client.Hubs` one per hub.
- Every method returns a result record, with one arm per response the operation declares. `EnsureSuccess()` on the task gives the success value, or throws an `ApiException` for any other arm. `ApiException` is an `HttpRequestException` that also has the status, the headers and the body. To handle each arm yourself, match on the result: see [Call an endpoint and handle its response arms](guides/responses.md).
- The options of the façade (the token, the `HttpClient`, the hubs) are in [The .NET client](reference/dotnet-client.md).

The Blazor sample registers its client the same way:

<!-- snippet: samples/frontends/blazor/Program.cs#blazor-register -->
```csharp
builder.Services.AddSampleBackendClient(opts =>
{
    opts.BaseAddress = backend;                            // e.g. new Uri("http://localhost:5080/")
    // No auth in the public SampleBackend. Real backends would set:
    // opts.AccessTokenProvider = ct => Task.FromResult(_tokenStore.Token);
});
```

## Where next

- **[Guides](README.md#guides):** response arms, query objects, files, hubs, signing in, CI, and moving an existing project over step by step.
- **[Feature overview](features.md):** what is supported for which target, and what is not yet.
- **[Reference](README.md#reference):** `signweave.yaml`, the CLI, and how each part of a backend is mapped.
- **The samples** under [`samples/frontends`](https://github.com/SignWeave/signweave/blob/main/samples/frontends/README.md): one small application per target against the same backend, and `auth-vue`, a Vue application that signs in against a second one.
