# SignWeave Quickstart

This guide walks you through generating a typed client against a real ASP.NET backend — first via the CLI, then via the build-integrated MSBuild task. It takes about five minutes end-to-end.

## Prerequisites

- **.NET 10 SDK.** The CLI and the MSBuild task run on .NET 10. Building the SignWeave repository itself needs the SDK its `global.json` pins (10.0.2xx or a later 10.0 feature band).
- **Node.js 18 or later** for the adapter SignWeave ships with the TypeScript clients, if you run them outside a browser.
- An ASP.NET Core project to generate against. The examples below use `samples/SampleBackend` from the SignWeave repo; any project with controllers or hubs will work.

## Getting the packages

While SignWeave is in alpha, its packages are published to the GitHub Packages registry of the `SignWeave/signweave` repository, not to nuget.org. The packages are private: you need read access to the repository, and NuGet needs a token even to install.

1. Create a personal access token (classic) with the `read:packages` scope.
2. Add the source once per machine, from a directory **outside a SignWeave checkout**:

   ```bash
   dotnet nuget add source "https://nuget.pkg.github.com/SignWeave/index.json" --name signweave --username YOUR_GITHUB_USER --password YOUR_TOKEN
   ```

   On Linux and macOS add `--store-password-in-clear-text`: NuGet cannot encrypt the password there.

**Inside a SignWeave checkout** the repository's own `NuGet.config` replaces every other source with nuget.org. A `dotnet tool install` run there does not see the source you added, and `dotnet nuget add source` would write into that tracked file. Install the tool from another directory, or run the CLI from source with `dotnet run --project src/SignWeave.Cli -- generate …`.

For a repository that others build, put the source into its `NuGet.config` instead, with the credentials taken from the environment. Map the packages to their sources, so that NuGet asks GitHub Packages for SignWeave only and nuget.org for everything else; without the mapping it asks every source for every package, and a failed login to one of them fails the restore.

```xml
<configuration>
  <packageSources>
    <clear />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
    <add key="signweave" value="https://nuget.pkg.github.com/SignWeave/index.json" />
  </packageSources>
  <packageSourceMapping>
    <packageSource key="nuget.org">
      <package pattern="*" />
    </packageSource>
    <packageSource key="signweave">
      <package pattern="SignWeave.*" />
    </packageSource>
  </packageSourceMapping>
  <packageSourceCredentials>
    <signweave>
      <add key="Username" value="%SIGNWEAVE_PACKAGES_USER%" />
      <add key="ClearTextPassword" value="%SIGNWEAVE_PACKAGES_TOKEN%" />
    </signweave>
  </packageSourceCredentials>
</configuration>
```

- **Both variables have to be set** wherever such a repository is restored. An unset one is sent as its literal text, and the restore fails with 401.
- **GitHub Actions in another repository:** store a token as a secret and pass it in those two variables. Within the organization the workflow's own `GITHUB_TOKEN` works too, once that repository was given access in each package's settings ("Manage Actions access") and the job has `permissions: packages: read`.
- **What needs the registry:** the CLI, a project that references `SignWeave.Build`, and a backend that references `SignWeave.Attributes`, on every restore. A generated client references no SignWeave package, so a project that only has a checked-in client builds without access.
- **Versions up to 1.0.0-alpha.5** were published to nuget.org and are still there. Without the source, `dotnet tool install --prerelease` finds those and installs 1.0.0-alpha.5 without an error; name the version to get a later one.

## Option A — CLI (dotnet tool)

Install the tool globally, from a directory outside a SignWeave checkout (see above):

```bash
dotnet tool install -g SignWeave.Cli --version 1.0.0-alpha.9
```

Generate a TypeScript client:

```bash
signweave generate \
  --project samples/SampleBackend/SampleBackend.csproj \
  --target typescript \
  --out ./generated-ts
```

You'll see five files written:

```
generated-ts/schema.ts
generated-ts/rest-client.ts
generated-ts/hub-client.ts
generated-ts/runtime/http-adapter.ts
generated-ts/runtime/http-client.ts
```

Swap `--target typescript` for `vue`, `react`, or `dotnet` to get the other adapters. The `vue` and `react` adapters additionally emit framework-specific wrappers under `composables/` or `hooks/`. The `dotnet` adapter emits a complete multi-targeted `*.Client.csproj`.

## Option B — MSBuild (build-integrated)

If you want the client to regenerate automatically whenever the backend is rebuilt, use `SignWeave.Build`.

Create a new csproj next to your backend — call it whatever you like (e.g. `Backend.Client.Ts.csproj`):

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <GenerateAssemblyInfo>false</GenerateAssemblyInfo>
    <IsPackable>false</IsPackable>
  </PropertyGroup>

  <ItemGroup>
    <PackageReference Include="SignWeave.Build" Version="1.0.0-alpha.9" />
  </ItemGroup>

  <ItemGroup>
    <SignWeaveBackend Include="..\Backend\Backend.csproj">
      <GeneratorTarget>typescript</GeneratorTarget>
      <OutputDir>$(MSBuildProjectDirectory)\generated-ts</OutputDir>
    </SignWeaveBackend>
  </ItemGroup>
</Project>
```

Then build normally:

```bash
dotnet build Backend.Client.Ts.csproj
```

The `SignWeaveGenerate` target fires before `CoreCompile`, walks the backend via Roslyn, and writes the output files under `generated-ts/`. Subsequent builds skip rewriting any file whose content didn't change, so downstream watchers (bundlers, TS compilers) don't re-trigger on no-ops.

You can list multiple `<SignWeaveBackend>` items — one client csproj can emit clients for several backends, one per target, as long as `OutputDir` is distinct.

### Available `SignWeaveBackend` metadata

| Metadata | Default | Meaning |
|---|---|---|
| `Identity` (the `Include=` path) | — | Path to the backend csproj. Required. |
| `GeneratorTarget` | `typescript` | An adapter (`typescript`, `dotnet`, `vue`, `react`), or a consumer `name` from `Config` (see [Consumers](#consumers-name-adapter-output)). |
| `OutputDir` | (empty) | Absolute or relative output folder. Will be created. Empty: the consumer's `output` from `Config`, else `$(MSBuildProjectDirectory)\generated`. |
| `Config` | (empty) | Optional path to a `signweave.yaml`. See below. |
| `RootNamespace` | `<BackendName>.Client` | Only used by the `dotnet` target. Overrides the `rootNamespace` target option (see below). |
| `ClientName` | `<BackendName>` | Only used by the `dotnet` target. Overrides the `clientName` target option (see below). |

## Configuring filters and renames (`signweave.yaml`)

Drop a `signweave.yaml` next to your backend (or anywhere you like — just point the CLI `--config` / MSBuild `Config` metadata at it):

```yaml
targets:
  - name: typescript
    exclude:
      - "MyCompany.Internal.**"
```

Renaming works through `[ClientRename]` on a type, a controller or a hub; `signweave.yaml` has no rename key yet (#85). On a property, an action or a hub method the attribute has no effect yet (#56). Unknown or misspelled keys produce warning `SW5001` (see [diagnostics.md](diagnostics.md)).

### Leaving out single controllers and hubs

A pattern is matched against the full name of a type, so it can name one controller or hub as well as a namespace:

```yaml
targets:
  - name: typescript
    exclude:
      - "MyCompany.Api.OrdersController"    # this controller gets no client
      - "MyCompany.Api.Legacy.**"           # nor does anything in this namespace
```

This is the way to move to a generated client step by step: exclude the controllers a hand-written client still covers, and take them off the list one at a time.

- **Prefer `exclude` for this.** `include` applies to DTOs as well: a list that names only controllers leaves their DTOs out, and the client then types them as `unknown` (warning `SW4002`). An `include` list has to cover the DTO namespaces too.
- **The DTOs of an excluded controller go with it** when nothing else in the client uses them. A type is generated when something that is generated for the target references it: an operation, a hub method, or another generated type. The same holds for the types of a single action or hub method under `[ClientExclude]`.
- **To keep such a type**, for example for a hand-written client that still uses it, put `[ClientInclude]` on it (for every consumer, or for the targets it names). An entry of the target's `include` list that is the type's full name, without a wildcard, does the same from the config (`"MyCompany.Api.Legacy.LegacyOrder"`; for a generic type the name without its type parameters). A type that is included explicitly in one of these two ways is generated whether or not something references it, as long as some action or hub method of the backend uses it.
- **An `include` pattern with a wildcard keeps nothing by itself.** It says which types may be generated, not that they are wanted: a type `"MyCompany.**"` covers still goes when nothing generated references it.
- `[ClientExclude]` on the controller does the same from the source, for every consumer or for the targets it names.

### Lower-case paths (`routeOptions.lowercaseUrls`)

A `[controller]` token is replaced by the name of the controller as it is written, so `[Route("api/[controller]")]` on `OrdersController` gives `/api/Orders`. ASP.NET Core matches paths without regard to case, so that works. If the backend sets `RouteOptions.LowercaseUrls` and you want the client to send the paths the backend generates itself (the ones in its OpenAPI document, its logs and its redirects), mirror the setting:

```yaml
routeOptions:
  lowercaseUrls: true
```

It is not detected from `Program.cs`. As in ASP.NET Core, it lower-cases the whole path, the written parts of a template as well as what replaces a token: `[Route("Api/V1/[controller]")]` gives `/api/v1/orders`. The names of route placeholders stay as they are, and so do the values a caller passes for them.

### Consumers: `name`, `adapter`, `output`

Each entry under `targets:` is a **consumer**: one generated client with its own surface (ADR 0022).

- `name` identifies the consumer.
- `adapter` is the generator that builds it: `typescript`, `vue`, `react` or `dotnet`. It defaults to `name`. A name that isn't an adapter id needs `adapter:`, and a consumer named after an adapter must use that adapter.
- `output` is its default output folder, relative to the `signweave.yaml`.

Several consumers can share an adapter:

```yaml
targets:
  - name: web
    adapter: vue
    output: ../web/src/api
    exclude: ["MyCompany.Api.Admin.**"]
  - name: admin
    adapter: vue
    output: ../admin/src/api
  - name: dotnet            # named after its adapter, so 'adapter' can be left out
    output: ../MyCompany.Client
```

- `signweave generate --project … --config signweave.yaml` without `--target` generates every consumer into its `output` and loads the backend once. The warnings of all consumers are checked together, so a failing `--warnings-as-errors` writes nothing. With several consumers each one needs an `output`, and `--out` is rejected.
- `--target admin` generates only that consumer. `--out` overrides its `output`.
- `--target vue` without a `vue` consumer in the config generates with the `vue` adapter and no config filters, as without a config.
- MSBuild: `GeneratorTarget` names the consumer. Without `OutputDir` metadata, its `output` applies.

In `[ClientInclude]`, `[ClientExclude]` and `[ClientRename]`, a `Targets` string matches one consumer by its name, or every consumer of an adapter by the adapter id:

- `Targets = new[] { "admin" }` applies only to `admin`.
- `Targets = new[] { "vue" }` applies to `web` and `admin`.

For renames, the most specific wins: a rename for the consumer beats a rename for its adapter, which beats an untargeted one. Matching is case-sensitive. A string that matches nothing (`"Admin"`, `"TypeScript"`) is warning `SW5003`.

Rules follow the precedence defined in [ADR 0004](adr/0004-filter-precedence.md):

1. `[ClientInclude]`/`[ClientExclude]`/`[ClientRename]` attributes on a type win.
2. `signweave.yaml` applies to anything not touched by an attribute.
3. Default behaviour (include public contracts) applies otherwise.

### Name collisions

Generated types use the simple C# name (no namespace), and clients use the controller or hub class name. Two types from different namespaces can therefore end up with the same name, for example `A.Contracts.Item` and `B.Contracts.Item`. The same goes for two controllers or hubs with the same class name. SignWeave never renames anything on its own. Generation fails instead, with one error that lists every collision for the target:

```
Type name collision for target 'typescript': 'A.Contracts.Item' and 'B.Contracts.Item' would both be emitted as 'Item'. Rename one of them with [ClientRename("…")] (optionally scoped with Targets = …).
```

To fix it, rename one side, either for every target or only for the targets that clash:

```csharp
[ClientRename("LegacyItem")]                                   // all targets
[ClientRename("LegacyItem", Targets = new[] { "typescript" })] // only the typescript target
```

The check runs per target after filters and renames, over the types that are generated for that target. So these are never reported:

- an excluded type;
- a type that nothing generated references: one that only an excluded controller or hub, an action or hub method under `[ClientExclude]`, a hub method that returns a stream, or a header or server-only parameter uses. This holds with an `include` list as well.

A type that is included explicitly (`[ClientInclude]`, or an `include` entry that is its full name) is generated although nothing references it, and so it takes part. Some rules differ by target:

- TypeScript (`typescript`, `vue`, `react`) can't overload by generic arity, so `Page` and `Page<T>` collide. The `dotnet` target allows both.
- Names that the generator imports next to your types are reserved:
  - TypeScript: `ApiError`, `HttpAdapter` and `RequestOptions` for types used in REST signatures (plus `Blob`, `FileResponse` and `FormData` once the client has files or forms), and `HubConnection` and `Unsubscribe` for types used in hub signatures.
  - `dotnet`: `DateOnly` and `TimeOnly`, `FileResponse` and `FileUpload` for types used in REST signatures once the client has files or forms, and the `Microsoft.AspNetCore.SignalR.Client` type names for types used in hub signatures.

## Target options (`options:`)

Each target can carry adapter-specific options. The `dotnet`, `vue` and `react` adapters have some; `typescript` has none.

### `dotnet`

```yaml
targets:
  - name: dotnet
    options:
      rootNamespace: Contoso.Client   # namespace + csproj/assembly name
      clientName: Contoso             # ContosoClient, AddContosoClient(), ...
```

| Option | Default | Effect |
|---|---|---|
| `rootNamespace` | `<BackendName>.Client` | Root namespace of the generated client; also names the generated `*.csproj` and therefore the assembly/package. Must be dot-separated C# identifiers that are not keywords. |
| `clientName` | `<BackendName>` (sanitized) | Prefix for the façade (`<Name>Client`, `I<Name>Client`), its options (`<Name>ClientOptions`) and the DI extension (`Add<Name>Client`). Must be a single C# identifier. |

With MSBuild, the `RootNamespace`/`ClientName` metadata on the `SignWeaveBackend` item wins
over these options, because it lives in the consuming project while `signweave.yaml` is shared
by every consumer.

### `vue` and `react`

```yaml
targets:
  - name: vue          # or react
    options:
      restWrappers: false   # no composables/use<Resource>Client.ts (react: hooks/use<Resource>Client.ts)
```

| Adapter | Option | Default | Effect |
|---|---|---|---|
| `vue` | `restWrappers` | `true` | `false` leaves the REST composables (`composables/use<Resource>Client.ts`) out. The hub composables (`composables/use<Hub>Hub.ts`) are generated either way. |
| `react` | `restWrappers` | `true` | `false` leaves the REST hooks (`hooks/use<Resource>Client.ts`) out. The hub hooks (`hooks/use<Hub>Hub.ts`) are generated either way. |

With `SignWeave.Build` the option is set in the `signweave.yaml` that the `Config` metadata names; there is no item metadata for it.

A REST wrapper only holds `create<Resource>Client(adapter)` for a component. A project that
creates its clients elsewhere, in stores for example, calls `create<Resource>Client` from
`rest-client.ts` itself and has no use for one file per controller. Nothing else in the
output changes, and nothing in it imports the wrappers. The next run deletes the wrapper
files an earlier run wrote (see "Stale files and `.signweave-manifest.json`"). For a backend without
hubs the output is then that of the `typescript` adapter.

### Validation

Options are validated when the config loads: an unknown key, an empty value, a value that is a list or a
mapping, an invalid name, a `restWrappers` that is not `true` or `false`, or options on a
target whose adapter takes none (`typescript`) fail generation with an error.

## What a REST method returns

An operation's result is built from its response arms: the statuses it declares, each with the body that may come with it.

- **One arm:** the method returns the body itself (`Promise<Order>`, `Task<Order>`), or nothing. A status that is not 2xx throws: an `ApiError` with `status` and `body` in TypeScript, an `HttpRequestException` in .NET.
- **Several arms:** the method returns a status-discriminated result and does not throw for a status (ADR 0013). That is the case for a `Results<Ok<T>, NotFound>` return type, for an operation behind `[Authorize]` (it has a 401 arm, see below), and for every operation once the backend declares global arms.
- **Every other status** arrives in the catch-all arm, with the response's text.
- A failure that is no response still throws: a network error, an abort.

```csharp
[HttpGet("{id}")]
public Results<Ok<ItemDto>, NotFound<ProblemDetails>> Get(Guid id) => ...;
```

```ts
const r = await items.get(id);
if (r.unexpected) {
    // The catch-all arm: a status the operation does not declare. r.body is the text.
    throw new Error(`HTTP ${r.status}`);
}
if (r.status === 404) {
    showMessage(r.body?.title ?? "Not found");      // ProblemDetails, optional (see "Error bodies")
    return;
}
show(r.body);                                       // ItemDto: only the 200 arm is left
```

Check `unexpected` first: the catch-all arm has `status: number`, which overlaps every declared status, so `status` narrows only once that arm is ruled out (ADR 0020).

```csharp
switch (await client.Rest.Items.GetAsync(id))
{
    case ItemsGetResult.Ok ok:
        Show(ok.Value);
        break;
    case ItemsGetResult.NotFound notFound:
        ShowMessage(notFound.Value?.Title ?? "Not found");
        break;
    case ItemsGetResult.Unexpected unexpected:
        throw new InvalidOperationException($"HTTP {unexpected.Status}: {unexpected.Body}");
}
```

In .NET the result is an abstract record `<Resource><Action>Result` with one nested record per status, named after the status (`Ok`, `Created`, `Accepted`, `NoContent`, `BadRequest`, `Unauthorized`, `Forbidden`, `NotFound`, `Conflict`, `UnprocessableEntity`, `InternalServerError`, and `Status418` for any other), and `Unexpected(int Status, string Body)`.

## The .NET client: one façade

The `dotnet` adapter generates a class library. `<Name>Client` is its way in (ADR 0012); `<Name>` is the backend project's name, or the `clientName` target option.

```csharp
using SampleBackend.Client.Extensions;

builder.Services.AddSampleBackendClient(options =>
{
    options.BaseAddress = new Uri("https://api.example.com/");
    options.AccessTokenProvider = ct => tokenStore.GetTokenAsync(ct);   // optional
});
```

`Add<Name>Client` registers the façade as a singleton, as `<Name>Client` and as `I<Name>Client`. Without dependency injection, create it with its options and dispose it: `await using var client = new SampleBackendClient(new SampleBackendClientOptions { BaseAddress = … });`.

```csharp
public sealed class OrderPage(ISampleBackendClient client)
{
    public Task<Order> LoadAsync(Guid id) => client.Rest.Orders.GetAsync(id);
}
```

- **`client.Rest.<Controller>`** is the REST client of one controller, **`client.Hubs.<Hub>`** the client of one hub. Both are created on first use.
- The façade owns one `HttpClient` and one connection per hub. Disposing it stops the connections.

| Option (`<Name>ClientOptions`) | What it does |
|---|---|
| `BaseAddress` | The backend's address. Required. Write it with a trailing `/` when it has a path (`https://example.com/api/`): REST paths are appended as relative URLs. |
| `AccessTokenProvider` | `Func<CancellationToken, Task<string?>>`: the bearer token, or `null` for none. It is asked for every REST request that has no `Authorization` header yet, and by a hub connection when it connects. |
| `ConfigureJson` | Changes the `JsonSerializerOptions` of the REST clients. They start with the property naming policy and the enum format SignWeave read from the backend. |
| `ConfigureHttpClient` | Changes the `HttpClient` after it is created: a timeout, default headers such as an API key. |
| `ConfigureAllHubs` | Changes the `IHubConnectionBuilder` of every hub. |
| `<Hub>Hub.AutoReconnect` | `true` by default: that hub's connection uses SignalR's `WithAutomaticReconnect()`. |
| `<Hub>Hub.Configure` | Changes the `IHubConnectionBuilder` of that hub. It runs before `ConfigureAllHubs`. |

- **Cookies and API keys** have no option of their own; set them in `ConfigureHttpClient` and in a hub's `Configure`.
- **The message handler is fixed:** the façade creates its `HttpClient` on an `HttpClientHandler` itself. `IHttpClientFactory` and handlers of your own cannot be plugged in yet (#89). The per-controller clients (`new OrdersClient(httpClient)`) are public and take any `HttpClient`.
- **A hub's URL** is the base address plus the path of the hub's `MapHub<T>("…")` call. It cannot be changed per hub yet (#79).
- Every method takes a `CancellationToken` as its last parameter.

## Hub clients

A hub gets a typed client: one method per hub method, and one `on…` method per method of the hub's receiver interface (`Hub<TClient>`, or `[HubReceiver(typeof(…))]` on a plain `Hub`).

**TypeScript.** `create<Hub>HubClient(connection)` wraps a SignalR `HubConnection` that you build and start. An `on…` method returns a function that ends the subscription.

```ts
import { HubConnectionBuilder } from "@microsoft/signalr";
import { createOrderTrackingHubClient } from "./generated/hub-client";

const connection = new HubConnectionBuilder()
    .withUrl("/hubs/order-tracking", { accessTokenFactory: () => session.token })
    .withAutomaticReconnect()
    .build();
const tracking = createOrderTrackingHubClient(connection);

const unsubscribe = tracking.onOrderStatusChanged((orderId, status, at) => show(orderId, status, at));
await connection.start();
await tracking.subscribeToOrder(orderId);
```

**Vue and React.** `use<Hub>Hub(options)` builds the connection, with SignalR's automatic reconnect, and stops it when the component's scope ends.

| Option | Meaning |
|---|---|
| `url` | The hub's URL, as you would pass it to `withUrl`. |
| `accessTokenFactory` | Passed to SignalR, which calls it when it connects: return the bearer token. |
| `autoConnect` | `false`: do not connect at once. Default `true`. |

- **Vue** returns `{ state, error, client, start, stop }`. `client` is a `ShallowRef` that is `null` until the connection is started, so attach handlers in a `watch` on it.
- **React** returns `{ state, error, client }`. `client` is `null` until the connection is started. The connection is rebuilt when `options.url` changes. With `autoConnect: false` the hook has no way to start the connection yet (#166).

```ts
const { client, state } = useOrderTrackingHub({ url: "/hubs/order-tracking", accessTokenFactory: () => session.token });

watch(client, (hub, _previous, onCleanup) => {
    if (!hub) return;
    onCleanup(hub.onOrderStatusChanged((orderId, status) => show(orderId, status)));
    void hub.subscribeToOrder(orderId);
});
```

**.NET.** `client.Hubs.<Hub>` connects by itself: the first call of a hub method starts the connection. Subscribe before that. An `On…` method returns an `IDisposable` that ends the subscription.

```csharp
var hub = client.Hubs.OrderTracking;
using var subscription = hub.OnOrderStatusChanged((orderId, status, at) => Show(orderId, status, at));
await hub.SubscribeToOrderAsync(orderId);          // connects, then invokes
```

- `StartAsync`, `StopAsync` and `RestartAsync` control the connection; `State` and `ConnectionId` describe it.
- `OnReconnecting`, `OnReconnected` and `OnClosed` report what happens to it.
- A connection reads its token when it connects. After the token changed, `RestartAsync()` connects again with the new one.

What the hub clients do not cover yet is listed under [Streams](#streams) and in [diagnostics.md](diagnostics.md) (`SW3xxx`). `[Authorize]` on a hub is not read (#46).

## Route parameters

A route placeholder (`{id}`) in an action's template, or in the controller's `[Route]` prefix, becomes a parameter of the client method. Names match as in ASP.NET Core, without regard to case. Every value is percent-encoded.

| Template | Client call | Request path |
|---|---|---|
| `orders/{id}`, `orders/{id:guid}` | `get("a b/c")` | `/orders/a%20b%2Fc` |
| `files/{*path}`, `files/{**path}` | `file("docs/a b.txt")` | `/files/docs/a%20b.txt` |
| `drafts/{id?}` with `string? id = null` | `draft()` | `/drafts` |
| | `draft("x")` | `/drafts/x` |
| `pages/{page=1}` with `int page` | `page(2)` | `/pages/2` |

- **Catch-all placeholder:** the value is the rest of the path, so the `/` between its segments stay and each segment is encoded.
- **Optional and default-valued segments:** the segment is left out when the caller passes no value. That needs a parameter the caller *can* leave out (nullable, or with a default value); a non-nullable one is always sent. ASP.NET Core matches a missing segment only at the end of the path, so a segment that something follows needs a value (`mid/{x?}/tail`), and of several optional segments at the end an earlier one needs a value when a later one has one.
- **Order:** parameters without a default come first, so an optional path parameter follows the required ones and the body.
- **Explicit names:** a parameter keeps its C# name in the client method, and its value goes where model binding reads it. `[FromRoute(Name = "id")] int orderId` fills `{id}`, and `[FromQuery(Name = "q")] string term` is sent as `?q=…`.
  - `[ModelBinder(Name = …)]` says no source. Under `[ApiController]` the framework then decides by the parameter's own name: a placeholder of that name makes it a route value, anything else a query value, read under the explicit name. A plain controller looks the explicit name up in the route, then in the query. The clients send what the framework reads.
  - A parameter whose value cannot reach the action is left out of the client method with warning `SW2008`: a route value under a name no placeholder has, and the second of two parameters that read one key.
- **Enums:** a path or query value is sent by its C# member name (`NextDay`), which is what model binding reads. It does not read the JSON wire name (`next_day`, or a `[JsonStringEnumMemberName]`). In TypeScript you still pass the wire name, as everywhere else; the client looks the member name up (ADR 0029).
  - **An enum the server writes as a number** is sent as that number from TypeScript, and by its member name from .NET. Model binding reads both.
  - **Behind a route constraint** both clients send the form that matches the route. The generator evaluates the built-in constraints for the enum's own numbers and names: `{status:int}`, `{status:range(0,9)}`, `{status:maxlength(1)}` or `{status:regex(^[[0-9]]+$)}` get the number, `{status:alpha}`, `{status:minlength(2)}` or `{status:regex(^[[A-Z]])}` the member name. Where both forms pass, or a constraint is one of your own, the default above stays.
- **Refused values:** a value that can never be a route value is refused before the request, because the request would reach another route (ADR 0030). TypeScript throws a `RangeError`, .NET an `ArgumentException`.
  - No value (`null`, `undefined`, empty) for a segment the route needs.
  - `.` or `..` as a whole segment, also as one segment of a catch-all value: a URL resolves them instead of sending them. As part of a segment they are sent (`v{version}` with `..` is `v..`).
  - A leading `/` in a catch-all value that starts the path (`{**rest}` without a prefix): it would name another root, or another host.

## Query objects (`[FromQuery]` on an object)

An object an action binds from the query stays one parameter of the client method. The client sends it member by member, under the keys ASP.NET Core's model binding reads (ADR 0031).

```csharp
public sealed class ItemFilter
{
    public string? Text { get; set; }
    public int Page { get; set; } = 1;
    public SortOrder Order { get; set; }
    public List<string>? Tags { get; set; }
    public Sorting? Sort { get; set; }                       // Field, Order
    [FromQuery(Name = "q")] public string? Search { get; set; }
}

[HttpGet] public ActionResult<ItemDto[]> List([FromQuery] ItemFilter filter) => ...;
```

```ts
await items.list({ page: 2, order: "descending", tags: ["a", "b"], sort: { field: "name" }, search: "x" });
// GET /items?Page=2&Order=Descending&Tags=a&Tags=b&Sort.Field=name&q=x
```

```csharp
await client.Rest.Items.ListAsync(new ItemFilter(Text: null, Page: 2, Order: SortOrder.Descending, Tags: ["a", "b"], Sort: new Sorting("name", null), Search: "x"));
```

- **Keys** are the C# property names, or the explicit name on a property (`[FromQuery(Name = …)]`, `[BindProperty(Name = …)]`, `[ModelBinder(Name = …)]`). They are not the wire names: model binding does not know the JSON naming policy. You pass the object as its generated type has it, in TypeScript with the wire names.
  - On a positional record put the name on the parameter (`record R([FromQuery(Name = "q")] string? Search)`). Model binding creates the record through its constructor and does not look at `[property: FromQuery(…)]`, and neither does the client.
- **Values** are written in the form model binding reads: an enum by its C# member name, numbers and dates invariantly. A member that is `null` or `undefined` is left out. A collection of values is a repeated key, a nested object is dot notation.
  - **A `byte[]` member** is one Base64 value. In TypeScript it is a `number[]`, and the client encodes it with the global `btoa`: browsers have it, and Node.js from version 16. An element that is no byte (not a whole number from 0 to 255) is refused with a `RangeError` before the request.
  - A *plain* `byte[]` query or path parameter is not sent like that from TypeScript yet: it goes out as one value per byte, which the server refuses (#171).
- **Prefix:** keys have no prefix, unless the query would be read wrongly without one. Then every key of the object gets the parameter's name in front (`filter.Page=2`):
  - the parameter has an explicit name (`[FromQuery(Name = "f")]` gives `f.Page=2`);
  - another query object or a plain query parameter of the action has the same key;
  - a key is the parameter's name or starts with it, for example a member `Term` of a parameter `term`.
- **Not sent:** a value in a property without a public setter, and a property with `[BindNever]` or `[JsonIgnore]`. The binder does not read them. The type you pass has only the second: a property the server never reads is not part of a type that is sent (see [Request and response shapes](#request-and-response-shapes)).
- **Left out with warning `SW2007`:**
  - a collection of objects, a dictionary, an object that contains itself and a type without a known text: a flat query cannot carry them;
  - a struct: model binding does not bind one. As the `[FromQuery]` parameter itself a struct makes the action fail, so use a class or a record class;
  - an object model binding cannot create: a record with several constructors that have parameters, or a class that is no record without a constructor without parameters. As the parameter itself it makes the action fail;
  - a member with a binding source of its own (`[FromHeader]`, `[FromRoute]`, `[FromBody]`, `[FromForm]`, `[FromServices]`): the server does not read it from the query.
- **Only an explicit `[FromQuery]`** makes an object a query object.

## Request and response shapes

A type does not mean the same when you send it and when you receive it (ADR 0033). The server computes some properties and never reads them:

```csharp
public sealed class Customer
{
    public required int Id { get; set; }
    public required string Name { get; set; }
    public string Display => $"{Name} #{Id}";       // written, never read
}

[HttpGet("{id}")] public ActionResult<Customer> Get(int id) => ...;
[HttpPut("{id}")] public ActionResult<Customer> Replace(int id, Customer customer) => ...;
```

**TypeScript, Vue, React:** a type that is sent and received, and differs between the two, is generated twice. The type's name is what you receive; the name with `Input` is what you send.

```ts
export interface Customer { id: number; name: string; display: string; }
export interface CustomerInput { id: number; name: string; }

// replace(id: number, body: CustomerInput): Promise<Customer>
const customer = await customers.get(1);
customer.name = "changed";
await customers.replace(customer.id, customer);                 // a Customer is a CustomerInput
await customers.replace(2, { id: 2, name: "new" });            // nothing to make up for `display`
```

- **One type where one is enough.** A type that is only sent (a query object, a request body) or only received keeps its name, in the shape of its direction. A type that is the same either way is generated once.
- **The `Input` type goes all the way down.** A field of `CustomerInput` whose type has two shapes is that type's `Input`, and so is an element, a dictionary value, a type argument (`Page<CustomerInput>`) and a variant of a union.
- **What you received you can send back** without a cast. The one exception: a member your backend requires explicitly (`required`, `[Required]`, `[JsonRequired]`) and leaves out when it writes, see [Optional fields](#optional-fields).
- **What the server reads** is what System.Text.Json reads: a property with a public setter or `init`, a parameter of the constructor (a positional record), a non-public setter with `[JsonInclude]`. It does not read a getter-only property, a property with a non-public setter, or one with `[JsonIgnore(Condition = JsonIgnoreCondition.WhenReading)]`. For a query object, model binding decides: it also fills a collection or an object in a property without a setter.
- **A type you included explicitly** (`[ClientInclude]`, an `include` entry by name) and that no generated method uses counts as sent and received: nothing says how you use it, so it gets an `Input` type when the two shapes differ.
- **A base class nothing names** has no interface: its members are in the interfaces of the types derived from it.
- **A property a constructor binds is read:** for a positional record, and for a derived class whose constructor passes it on to its base.
- **`<Name>Input` is a name like any other.** If your backend has a type of that name, generation fails with a [name collision](#name-collisions); rename one of the two with `[ClientRename]`. A rename of the type renames its `Input` type too.

### Optional fields

Whether a key may be absent is a question with two answers, one per direction:

```csharp
public sealed class Customer
{
    public required string Name { get; init; }
    public string? Note { get; set; }
}
```

```ts
export interface Customer { name: string; note: string | null; }          // received: the server always writes the key
export interface CustomerInput { name: string; note?: string | null; }    // sent: you may leave it out
```

- **In a response a field is optional only if the server can leave its key out.** System.Text.Json writes every property, a `null` as `null`, unless an ignore condition says otherwise:
  - `DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull` in `AddJsonOptions` makes every nullable response field optional; `WhenWritingDefault` also every value type, whose default is left out (`count?: number`);
  - `[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]` (or `WhenWritingDefault`) does the same for one property, and `[JsonIgnore(Condition = JsonIgnoreCondition.Never)]` exempts one from the options.
- **In a request a field is optional as before:** when it has a default, an initializer or a nullable type, and is not `required`.
- **A request never needs a key the response may lack.** Where the server leaves a member out (a `null` under `WhenWritingNull`, a default under `WhenWritingDefault`), it also reads a request without the key as that null or default. So `record Memo(string Name, string? Text)` under `WhenWritingNull` is `text?: string | null` both ways and stays one type. Only a member you require explicitly (`required`, `[Required]`, `[JsonRequired]`) stays required: the server refuses a request without it, and for such a type what you received may lack the key you have to send.
- **`| null` does not depend on any of this.** A field that is left out when `null` keeps `| null`.
- **A type whose two answers differ gets its `Input` type,** like one with a computed property. A positional record without default values has the same answer twice and stays one type. Under `WhenWritingNull` or `WhenWritingDefault` fewer types differ, because the members the server leaves out are optional both ways.
- **`ProblemDetails`** keeps its optional members: ASP.NET Core leaves them out when they are null.
- SignWeave reads `DefaultIgnoreCondition` from your `Program.cs`, like the naming policy. If it cannot see it there, [pin it](#forcing-the-rest-json-options-escape-hatch).

**.NET:** one record per type. A record that is only sent has no property the server never reads, and a record that is only received none the server never writes. A record that is sent and received keeps all of them, so its constructor still takes a value for `Display`, which the server ignores.

## 401 and 403 from `[Authorize]`

The authentication/authorization middleware answers before your action runs, so its 401 and 403 aren't in the action's `Results<…>`. SignWeave derives them from the same metadata ASP.NET evaluates: `[Authorize]` and subclasses of `AuthorizeAttribute` on the action, the controller and its base classes.

- **401 (no body):** added when the endpoint requires authentication.
- **403 (no body):** added as well when there is an authorization requirement: a `Policy`, `Roles`, or a custom `AuthorizeAttribute` subclass. `[Authorize]` alone, or with only `AuthenticationSchemes`, can't produce a 403.
- **`[AllowAnonymous]`:** anywhere, it removes both.
- **Merging:** derived arms merge with your own arms of the same status. A `ForbidHttpResult` in the handler and a derived 403 become one arm.
- **Single-response endpoints become results:** an endpoint that used to return a bare `T` now returns a status-discriminated result, so callers handle 401 explicitly instead of catching an exception.

SignalR hubs are not covered.

### Authorization without an attribute

A fallback policy and `MapControllers().RequireAuthorization(…)` require authorization without any attribute. SignWeave detects both in the backend's source and derives the same arms from them (ADR 0032):

```csharp
builder.Services.AddAuthorization(o =>
    o.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
// or
app.MapControllers().RequireAuthorization("staff");
```

- **A fallback policy** applies to the operations without authorization metadata of their own. An operation under `[Authorize]` is not affected by it, as in ASP.NET Core.
- **`RequireAuthorization` on the controllers** applies to every operation, next to its own attributes: with a policy, an operation under a plain `[Authorize]` gets a 403 arm as well. A route group hands it down: `app.MapGroup("api").RequireAuthorization().MapControllers()` is read like the direct call, also through a local variable. Controllers mapped on a group that comes from another method are warning `SW2009`.
- **`[AllowAnonymous]`** still removes both arms.
- **401 only** when the policy recognisably requires an authenticated user and nothing else: `RequireAuthenticatedUser()` alone, `DefaultPolicy`, `RequireAuthorization()` without arguments. Anything more, also a policy name, gives 401 and 403.
- **A policy built elsewhere** (a variable, a method) is not followed: warning `SW2009`, and no arm is derived from it. Say what it requires in `signweave.yaml`; a key that is present replaces the detection:

```yaml
responses:
  fallbackAuthorization: authenticated     # none | authenticated (401) | policy (401 and 403)
  controllerAuthorization: policy          # what MapControllers().RequireAuthorization(…) requires
```

## Error bodies (`ProblemDetails`)

ASP.NET Core's RFC 9457 error body is available in every generated client, even though it is a framework type. It appears as soon as an endpoint references it, and include/exclude rules don't apply to it:

```csharp
public Results<Ok<ItemDto>, NotFound<ProblemDetails>> Get(Guid id) => ...;
public Results<Created<ItemDto>, ValidationProblem, Conflict<ProblemDetails>> Create(ItemDto item) => ...;
```

- **Standard members:** `type`, `title`, `status`, `detail` and `instance` are optional. Their wire names are fixed lowercase, independent of your naming policy.
- **Extension members:** these (e.g. `traceId`) are written next to the standard members. TypeScript exposes them through an index signature (`[key: string]: unknown`). In .NET they land in `Extensions` (a `[JsonExtensionData]` dictionary of `JsonElement`).
- **`ValidationProblem`:** maps to a 400 whose body is `HttpValidationProblemDetails`, adding a required `errors: { [field]: string[] }`. MVC's `ValidationProblemDetails` is available under that name too.
- **Your own subclasses:** a type like `class OutOfStockProblem : ProblemDetails` inherits the standard members in the client.
- **`ProblemHttpResult`** (`TypedResults.Problem(...)`): its status code is only known at runtime, so it can't be part of the typed result. Prefer status-typed results such as `NotFound<ProblemDetails>` whenever the status is fixed. Otherwise declare the statuses with `[ProducesResponseType<ProblemDetails>(404)]` (see below). Without either, generation warns, and those responses arrive in the catch-all arm.
- **`JsonHttpResult<T>`** (`TypedResults.Json(value, statusCode: …)`): the same holds. It is not read as a 200 response. Name the type in an annotation, `[ProducesResponseType<LoginProblem>(401)]`, and it is the body of that status; without one, generation warns (`SW2001`). For a plain 200 return `Ok<T>`.

The body of an error arm is optional (ADR 0027), because a proxy or CDN in front of the backend can answer the same status with plain text, HTML or nothing:

```ts
const r = await items.get(id);
if (!r.unexpected && r.status === 404) {
    // r.body is missing when the 404 isn't the backend's.
    showMessage(r.body?.title ?? "Not found");
}
```

```csharp
if (await items.GetAsync(id) is ItemsGetResult.NotFound notFound)
{
    // notFound.Value is null when the 404 isn't the backend's.
    ShowMessage(notFound.Value?.Title ?? "Not found");
}
```

The clients parse an error body only when the response's content type is JSON (`application/json`, `application/problem+json`, …) or absent, and they never throw for a declared error status. 2xx arms keep their required body.

### Empty errors filled by status code pages

With `AddProblemDetails()` and `UseStatusCodePages()` the server writes a `ProblemDetails` into every error response that has no body: an action's `NotFound()`, and the 401 and 403 of the authorization middleware. SignWeave detects the two calls (ADR 0032), and every error arm without a body then has an optional `ProblemDetails` body: `{ status: 404 }` becomes `{ status: 404; body?: ProblemDetails }`, and `NotFound` becomes `NotFound(ProblemDetails? Value)`.

- **Optional,** because the middleware only fills what passes it. Registered behind `UseAuthorization()`, it never sees that middleware's 401.
- **An arm with a body stays as it is,** and so does an arm from a global declaration (below).
- **Status code pages with a handler or a format of their own,** `UseStatusCodePagesWithReExecute` and `UseStatusCodePagesWithRedirects` change nothing. Next to `AddProblemDetails()` they are warning `SW2009`: say what they write with `responses.emptyErrorBody: problemDetails` or `none` in `signweave.yaml`. The key replaces the detection.

### A status the operation does not declare

Every other status arrives in the catch-all arm, with the response's text in `body`. When the response's content type is JSON and the text parses, the arm also has the parsed value in `json` (ADR 0020), so an error object written by a middleware does not have to be parsed again:

```ts
const r = await items.get(id);
if (r.unexpected) {
    // r.body is always the text; r.json is there only for a JSON response.
    const error = r.json as { code?: string } | undefined;
    showMessage(error?.code ?? `HTTP ${r.status}`);
}
```

```csharp
if (await items.GetAsync(id) is ItemsGetResult.Unexpected unexpected)
{
    // unexpected.Body is always the text; unexpected.Json is null unless the response is JSON.
    var code = unexpected.Json is { ValueKind: JsonValueKind.Object } json && json.TryGetProperty("code", out var value) ? value.GetString() : null;
    ShowMessage(code ?? $"HTTP {unexpected.Status}");
}
```

The value is not typed (`unknown`, `JsonElement?`). A response without a content type is not tried.

## One error body for the whole API

When a middleware writes your errors (an exception handler that answers 400, 404 or 500 with one error type, an authorization result handler that writes 403), no action shows it. Declare it once, the way ASP.NET Core itself is told: as a response type among MVC's global filters (ADR 0032). ApiExplorer, and with it your OpenAPI document, reads the same declaration.

```csharp
builder.Services.AddControllers(options =>
{
    options.Filters.Add(new ProducesResponseTypeAttribute(typeof(ErrorInfo), 400));
    options.Filters.Add(new ProducesResponseTypeAttribute<ErrorInfo>(401));
    options.Filters.Add(new ProducesResponseTypeAttribute<ErrorInfo>(403));
    options.Filters.Add(new ProducesResponseTypeAttribute<ErrorInfo>(500));
});
```

- **Every operation gets these arms** (global arms), typed with the declared body: `{ status: 400; body?: ErrorInfo }`, `BadRequest(ErrorInfo? Value)`.
- **401 and 403 are different:** they never add an arm. They give their body to the arm that `[Authorize]` derives (see above), so an anonymous operation has no 401 or 403 arm, and an operation under a plain `[Authorize]` has a typed 401 and no 403.
- **Error statuses only:** a global arm is declared for 400 to 599. A response type added globally for another status is not applied (warning `SW2009`).
- **An arm the action declares itself wins:** for a status in its return type (`BadRequest<OwnError>`) or in an annotation on the action or its controller, the global declaration does not apply. Nothing is merged. One exception: an action under `[Authorize]` that answers 401 or 403 itself without a body (`UnauthorizedHttpResult`, `ForbidHttpResult`) shares the arm of the middleware's 401 or 403, which has the global body.
- **A global 400 claims every 400 of an operation,** also the automatic validation response of `[ApiController]`, which is a `ValidationProblemDetails` and would be read as the global type. If the backend keeps that response, give it the same type (`ApiBehaviorOptions.InvalidModelStateResponseFactory`) or leave 400 out of the global declaration for now (#214).
- **Every operation then returns a status-discriminated result, never a bare value.** An operation that returned `Promise<Order>` / `Task<Order>` and threw on an error status returns a result with a 200 arm and the global arms. A global 401 or 403 alone does not have this effect.
- **Detected where it is written:** in the options lambda of `AddControllers`, `AddControllersWithViews`, `AddMvc`, `AddMvcOptions` or `Configure<MvcOptions>`, also in a helper method the lambda calls, with a constant status; `Filters.Insert` is read like `Filters.Add`. A filter SignWeave finds but cannot read is warning `SW2009`, for example one built elsewhere, or a subclass of the attribute that takes anything but a type and a status. Not followed, without a warning: a method group (`AddControllers(Configure)`) and a helper of a helper. A condition around the call is not evaluated: the filter counts as added.
- **A type named `ApiError`** clashes with the TypeScript runtime's own `ApiError` (see [Name collisions](#name-collisions)); name it otherwise or use `[ClientRename]`.

If the backend declares it in a way SignWeave cannot see, or not at all, say the same in `signweave.yaml`. The key replaces the detection, and an empty list declares that there is none:

```yaml
responses:
  global:
    - type: MyApp.Errors.ErrorInfo        # the full name of the type
      statuses: [400, 401, 403, 500]
```

A type name the backend does not have is warning `SW5004`, and so is a generic type, which cannot be named. A status that is no error status has no effect (warning `SW5002`).

A note for backends that also publish OpenAPI: with a global response type, ApiExplorer no longer reports the 200 of an action that returns `ActionResult<T>` without an annotation of its own. SignWeave's clients keep that arm.

## Response annotations (`[ProducesResponseType]`)

When the return type can't describe a response, SignWeave reads the same annotations as MVC's ApiExplorer (and therefore your OpenAPI document). Typical cases are a `ProblemHttpResult`, or an untyped `IActionResult`.

```csharp
[HttpGet("{id}")]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
public Results<Ok<ItemDto>, ProblemHttpResult> Get(Guid id) => ...;

[HttpDelete("{id}")]
[ProducesResponseType(StatusCodes.Status204NoContent)]
[ProducesResponseType(StatusCodes.Status404NotFound)]   // untyped error: ProblemDetails under [ApiController]
public IActionResult Delete(Guid id) => ...;
```

- **Where:** annotations on the action and on the controller (or its base classes) are read. For the same status, the action's annotation wins.
- **Precedence over `Results<…>`:** for a status an annotation declares, the annotation replaces the arm from `Results<…>`.
- **Untyped annotations:** a success status takes the declared return type. An error status takes `[ProducesErrorResponseType]`, otherwise `ProblemDetails` under `[ApiController]`.
- **Untyped results:** `IActionResult`, `ActionResult` and `IResult` say nothing about success, so the client expects status 200 without a body (warning `SW2006`). An annotation for a success status replaces that 200: with `[ProducesResponseType<ItemDto>(201)]` the result has a 201 arm and no 200 arm. Annotations for error statuses alone leave it, and the warning.
- **Not read:** `[ProducesDefaultResponseType]` and API conventions.

## The TypeScript `HttpAdapter`

The TypeScript clients send every request through an `HttpAdapter` you pass in. SignWeave generates one, built on `fetch`, as `runtime/http-client.ts` (ADR 0034):

```ts
import { createHttpAdapter } from "./generated/runtime/http-client";
import { createOrdersClient } from "./generated/rest-client";

const adapter = createHttpAdapter({
    baseUrl: "https://api.example.com",
    headers: () => ({ Authorization: `Bearer ${session.token}` }),
    onUnauthorized: () => session.refresh(),     // true: the request is sent once more
});

const orders = createOrdersClient(adapter);
```

| Option | What it does |
|---|---|
| `baseUrl` | Stands in front of every path: `https://api.example.com`, `/backend`, or `""` for the page's own origin. A trailing `/` is ignored. A base URL with a query or a fragment is refused with a `TypeError` when the adapter is created. |
| `headers` | A function that returns the headers for a request, or a promise of them. It is called for **every** request, and again for a repeated one, so it reads the token that is current. A header whose value is `undefined` is not sent, so `token ? { Authorization: … } : {}` and `{ Authorization: token && … }` both work. A header the client sets itself (`Content-Type` of a JSON body) wins over one of the same name, whatever the case of the two names. |
| `credentials` | Passed to `fetch`: `"include"` sends cookies to another origin. |
| `onUnauthorized` | Called when a response is 401. Resolve to `true` to send the request once more, to `false` to hand the 401 to the caller. |

**After a 401:**

- **One call at a time.** Requests that are answered with 401 while a call of `onUnauthorized` runs wait for that call; it is not started a second time. A token is renewed once, however many requests were on their way.
- **A call's outcome is that of every request that was sent before it finished,** also of one whose 401 arrives later. Only a request that was sent after the call finished can start a new one.
  - **`true`:** the request is sent once more. `headers` is asked again, so it has the new token.
  - **`false`:** the caller gets the 401 as it is: as the `{ status: 401 }` arm of a result, or as an `ApiError`. Three requests on their way when the session ends are one call, not three.
  - **A throw:** the request fails with that error, and nothing is repeated. Return `false` for "the session is over", and throw only for what the caller should see as a failure.
- **Each request is repeated at most once.** If the answer is 401 again, the caller gets it, and `onUnauthorized` is not called for it.
- **A request that starts while a call runs is not held back.** It goes out with the headers of that moment, is answered with 401, and is repeated after the call: one round trip that a queue would have saved, and no request that hangs because a renewal does.
- **An abort ends the wait.** A request whose signal is aborted while `onUnauthorized` runs fails with the abort at once and is not repeated; the call goes on for the others.
- **Without `onUnauthorized`** a 401 is a response like any other.

A status that is not 2xx is not an error for the adapter: the generated client decides what it is. The adapter throws only what `fetch` throws, a network failure or an abort.

### Aborting a request

Every generated REST method takes `options` as its last parameter:

```ts
const controller = new AbortController();
const page = await orders.list(20, undefined, { signal: controller.signal });

controller.abort();      // the pending call rejects with an AbortError
```

`RequestOptions` has `signal` today. It is an object so that a later option needs no new parameter. An action parameter that is itself called `options` keeps its name and its place; the generated one is then called `__options`. The Vue composables and React hooks hand out the client itself, so its methods take the same options.

### A token for some clients only

A client is created per controller and takes the adapter it sends with. An API with anonymous and authenticated endpoints therefore needs no switch inside one adapter: create two, and give each client the one that fits.

```ts
const anonymous = createHttpAdapter({ baseUrl });
const authenticated = createHttpAdapter({
    baseUrl,
    headers: () => ({ Authorization: `Bearer ${session.token}` }),
    onUnauthorized: async () => {
        const renewed = await auth.refresh({ refreshToken: session.refreshToken });
        if (renewed.status !== 200) return false;        // the session is over: the caller gets the 401
        session.token = renewed.body.token;
        return true;
    },
});

const auth = createAuthClient(anonymous);            // login, refresh
const orders = createOrdersClient(authenticated);
```

The client that renews the token uses the anonymous adapter. On the authenticated one, a 401 from the refresh endpoint would call `onUnauthorized` from inside itself and wait for its own result.

Which operations need a token is in the generated types: an operation behind `[Authorize]` has a `{ status: 401 }` arm, an anonymous one has none (see [401 and 403 from `[Authorize]`](#401-and-403-from-authorize)). A controller that mixes both takes the authenticated adapter; a token on an anonymous call does no harm.

### Writing your own adapter

For another HTTP library, or for what the shipped adapter does not do (retries, logging, a request timeout), implement the interface from `runtime/http-adapter.ts`. Nothing imports `runtime/http-client.ts` unless you do.

```ts
import type { HttpAdapter } from "./generated/runtime/http-adapter";

export function createLibraryAdapter(http: HttpLibrary): HttpAdapter {
    return {
        async request(req) {
            const answer = await http.send({
                method: req.method,
                url: req.path,
                params: req.query,              // a collection as repeated keys: ?tag=a&tag=b
                headers: req.headers,
                data: req.body,
                signal: req.signal,
                responseType: "blob",
                acceptEveryStatus: true,        // a 404 is a response, not an exception
            });
            const blob: Blob = answer.data;
            return {
                status: answer.status,
                headers: { get: (name) => answer.headers[name.toLowerCase()] ?? null },
                text: () => blob.text(),
                blob: async () => blob,
            };
        },
    };
}
```

- **The response** is a structural subset of the fetch API's `Response`: `status`, `headers.get()`, `text()`, `blob()`, and optionally `body`. An adapter built on `fetch` returns the response as it is.
- **The client reads each body exactly once,** with `text()` for JSON, and through `blob()` or `body` for a file.
- **`body`** is the response as a stream. An adapter that has none leaves it out; a file's `stream()` is then the stream of its `Blob`.
- **`headers.get("Content-Type")`** decides whether an error body is parsed (ADR 0027), so it has to report the response's real content type, or `null`.
- **`query`** values that are `undefined` are left out, and an array is one pair per value.
- **A `FormData` request body** must be passed on without a `Content-Type` header; the platform adds one with the multipart boundary.
- **`signal`** is the caller's `options.signal`. An adapter that ignores it still works; its requests just cannot be aborted.

To add to the shipped adapter instead of replacing it, wrap it: an `HttpAdapter` that calls `inner.request(…)` is one too.

## File downloads

An operation that answers with a file has a binary response:
- `TypedResults.File` or `Stream` (`File*HttpResult`, `PushStreamHttpResult`), also as a `Results<…>` arm;
- an MVC `FileResult` or one of its subclasses, also as `ActionResult<T>`;
- a returned `Stream`;
- `[ProducesResponseType(typeof(FileResult), 200, "image/png")]` on an `IActionResult`.

| Target | Type | Notes |
|---|---|---|
| TypeScript, Vue, React | `FileResponse` | `fileName`, `contentType`, `size`, and the body through `stream()` or `blob()`, read once. In a multi-status union the arm is `{ status: 200; body: FileResponse }`. |
| .NET | `FileResponse` | `Content` (a `Stream`), `ContentType`, `FileName`, `Length`. The response is read as soon as its headers arrive, and the `FileResponse` owns it: **dispose it**. In a union the arm is `Ok(FileResponse Value)`. |

```ts
const report = await files.report();
report.fileName;                                   // "report.csv", from Content-Disposition; undefined without one
report.contentType;                                // "text/csv", or null
report.size;                                       // bytes, from Content-Length; undefined without one, or when compressed

const blob = await report.blob();                  // the whole file in memory; a File named "report.csv"
const url = URL.createObjectURL(blob);
```

```ts
// A large file, without holding it in memory:
const backup = await files.backup({ signal });
await backup.stream().pipeTo(await fileHandle.createWritable());
```

```csharp
await using var report = await client.Rest.Files.ReportAsync();
await using var target = File.Create(report.FileName ?? "report.csv");
await report.Content.CopyToAsync(target);
```

**The TypeScript `FileResponse`:**

- **Nothing is read until you ask.** The method returns when the headers are there. `stream()` and `blob()` read the body, and it can be read once: a second call of either throws a `TypeError`.
- **A failure while the body arrives comes from `blob()` or from reading the stream,** not from the method: a connection that breaks halfway, or an abort. Put those calls inside the `try` as well.
- **`fileName`** is `filename*` if the header has it, else `filename`, and of either only the last path segment: a server that sends `../../x` or `C:\dir\x` names the file `x`. It is still a name the server chose, so check it before you use it as a path.
- **`stream()`** is the response's own stream with the shipped adapter and any other on `fetch`. With an adapter that has no `body` it is the stream of the `Blob`, so the file is in memory after all.
- **`blob()`** is a `File` with the server's file name when the response names one and the platform has `File`; its `type` is the content type.
- **`size`** is what `Content-Length` says, and `undefined` when the response has a `Content-Encoding`: the header then counts the compressed bytes, not the file's. A response sent in chunks has no length either. A cross-origin frontend sees `Content-Encoding` only if the backend exposes it (`WithExposedHeaders`); without that, the `size` of a compressed download is the compressed length.
- **Aborting** with `options.signal` also ends a download that is being read.
- **A download you never read** keeps its connection until the response is garbage-collected; call `stream().cancel()` to let go of it at once.

Content types come from `[ProducesResponseType(…, "image/png")]` or `[Produces("text/csv")]`; otherwise a file is `application/octet-stream`. A `byte[]` body stays JSON: System.Text.Json writes it as a base64 string.

**Cross-origin frontends** can read the file name only if the backend exposes the header: `policy.WithExposedHeaders("Content-Disposition")`. Without it, `fileName` is `undefined`.

## File uploads

An action that binds form data sends `multipart/form-data`, always, with or without files:
- `IFormFile` (one file);
- `IFormFileCollection` or a collection of `IFormFile` (several files);
- `[FromForm]` values;
- a DTO under `[FromForm]` or with `IFormFile` members, whose members become the form fields;
- `IFormCollection` (the whole form).

The client method takes one `form` argument in the place of a body:

| Target | Form | Files |
|---|---|---|
| TypeScript, Vue, React | An object with one member per form key, e.g. `{ file: Blob; title?: string \| null; tags?: string[] }`. The whole form (`IFormCollection`) is a `FormData`. | `Blob`; a `File` keeps its name. Several files are `Blob[]`. |
| .NET | A generated record `<Resource><Action>Form`, with required members first and optional ones defaulting to `null`. The whole form is a `MultipartFormDataContent`. | `FileUpload(Stream Content, string FileName, string? ContentType = null)`; several files are `IReadOnlyList<FileUpload>`. The caller owns the stream. |

```ts
const file = input.files?.[0];
if (file) await files.upload({ file, title: "Holiday" });
```

```csharp
await using var stream = File.OpenRead("photo.png");
await client.Rest.Files.UploadAsync(new FilesUploadForm(new FileUpload(stream, "photo.png", "image/png"), Title: "Holiday"));
```

- **Field names** are what MVC binds: an explicit `[FromForm(Name = …)]`, else the parameter name, else the camel-cased member name of a DTO. MVC matches form keys case-insensitively, and a DTO binds without a prefix.
- **Values** are sent as text: numbers and dates invariantly (dates as ISO 8601), enums by number from .NET, and from TypeScript by C# member name, or by number where the server writes the enum as one. MVC binds an enum by its member name or its number, but not by its JSON wire name (a naming policy, `[JsonStringEnumMemberName]`).
- **A member that is an object or a collection of objects** can't travel in a flat form. It is left out with warning `SW2005`.

## Streams

- **A REST action that returns `IAsyncEnumerable<T>`** sends a JSON array, and the client reads it whole: `T[]` in TypeScript, `IEnumerable<T>` in .NET.
- **A hub method that returns a stream** (`IAsyncEnumerable<T>`, `ChannelReader<T>`) is left out of the generated hub clients, with warning `SW3002`; they cannot call one yet. The hub's other methods are generated. Call it on a SignalR connection, as below. The plain TypeScript and .NET hub clients are built around a connection you already have; the Vue composable, the React hook and the .NET façade keep theirs to themselves, so with those it takes a connection of your own.
- **A hub method that takes a stream** is generated, with that parameter untyped (`unknown`, `object`) and warning `SW3003`. Pass the SignalR client's stream object: a `signalR.Subject` in TypeScript, an `IAsyncEnumerable<T>` or a `ChannelReader<T>` in .NET.
- **The type of a stream's items is not generated for the stream's sake.** No generated signature names it, so it is in the client only when something else there uses it. For the raw call, type the item yourself, or put `[ClientInclude]` on the item type in the backend (or name it in the target's `include` list): then it is generated and you can write `connection.stream<Item>(…)` / `StreamAsync<Item>(…)` with it.

```ts
connection.stream<number>("Counter", 3).subscribe({ next: n => console.log(n), complete() {}, error: console.error });
```

```csharp
await foreach (var n in connection.StreamAsync<int>("Counter", 3)) Console.WriteLine(n);
```

## Warnings and CI

Every warning has a stable code and names what it's about, e.g. `warning SW2006: Items.GetImage: …`. By default the run still succeeds. In CI, make it strict:

- `--warnings-as-errors`: any warning fails the run, and nothing is written.
- `--warnings-baseline <file>`: the warnings listed in the file (`CODE subject` per line) are accepted, and any other warning fails. `--update-warnings-baseline` writes the current warnings into it.
  - This is how to accept a warning in one place and keep it an error everywhere else: the subject is the operation, the type or the config key, so `SW2004 Orders.Cancel` accepts the two bodies of that one operation.
  - A baseline is strict by itself. `--warnings-as-errors` adds nothing to it.
- With `SignWeave.Build`, use MSBuild's `MSBuildWarningsAsErrors` / `MSBuildWarningsAsMessages` with the codes.

All codes are listed in [diagnostics.md](diagnostics.md).

### Is the committed client up to date?

If the generated files are committed, CI can fail when the backend changed and nobody regenerated. Add `--check` to the command that generates:

```
dotnet build path/to/Backend.csproj
signweave generate --project path/to/Backend.csproj --config signweave.yaml --warnings-baseline signweave.warnings-baseline --check
```

`--check` extracts and generates as usual, but writes nothing: no generated file, no manifest, and it deletes nothing. It compares what the run would write with the output folder, and exits with 1 when a file differs. Each differing file is one line on stdout, with its full path (shortened here):

```
changed path/to/generated/rest-client.ts
missing path/to/generated/schema.ts
stale path/to/generated/composables/useOrdersClient.ts
error: 3 generated file(s) out of date (1 changed, 1 missing, 1 stale); nothing was written. Run the same command without --check and commit the result.
```

- **`changed`**: the file is there with other content. **`missing`**: the run would write it, and it is not there. **`stale`**: `.signweave-manifest.json` lists it, and the run no longer generates it.
- When nothing differs, the run prints `up to date: <folder> (<n> files)` and exits with 0.
- The manifest is checked like a generated file. A folder without one, or no folder at all, is a difference, not an error.
- With several consumers in `signweave.yaml`, each is checked against its own `output`, and one difference anywhere fails the run.
- The warnings policy applies as in a normal run and fails first. `--check` can't be combined with `--update-warnings-baseline`, because a check writes nothing.
- **Build first.** The generator reads referenced projects from their compiled assemblies.
- **The same tool version as locally.** A generated file names the version that wrote it in its first line, so another version is a difference. Pin it, for example as a local tool in `.config/dotnet-tools.json`. When every differing file differs only in that line, the files are marked `(only the line that names the tool version)` and the run says so.
- **Line endings.** Generated files have LF, and the check compares the bytes. A file that git checked out with CRLF (`core.autocrlf`) is a difference, marked `(only line endings: CRLF on disk, LF generated)`. A `.gitattributes` line such as `path/to/generated/** text eol=lf` keeps the files as written.
- `--check` is a CLI flag. `SignWeave.Build` has no counterpart.
- **Cache** the NuGet packages (`~/.nuget/packages`) as for any .NET build. The generator has no cache of its own.

## `TypedResults` and `Results<…>` in controllers: two JSON option sets

A controller action that returns `IResult` (`TypedResults.Ok(…)`, `Results<Ok<T>, NotFound>`, …) writes its response with the **HTTP JSON options** (`ConfigureHttpJsonOptions`), not with `AddJsonOptions`. Request bodies and `ActionResult<T>` responses always use `AddJsonOptions`. SignWeave types the client with `AddJsonOptions`, so configure both alike, ideally from one helper:

```csharp
builder.Services.AddControllers().AddJsonOptions(o => ConfigureJson(o.JsonSerializerOptions));
builder.Services.ConfigureHttpJsonOptions(o => ConfigureJson(o.SerializerOptions));
builder.Services.AddSignalR().AddJsonProtocol(o => ConfigureJson(o.PayloadSerializerOptions));

static void ConfigureJson(JsonSerializerOptions o)
    => o.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
```

When the two differ in property naming, enum format or ignore condition, generation reports warning `SW1002` with the affected operations (ADR 0025).

## Forcing the REST JSON options (escape hatch)

Normally `JsonOptionsDetector` reads your backend's `Program.cs` to infer the REST
client's JSON property- and enum-naming policy and the ignore condition. When detection is wrong — or can't run
(e.g. an isolated consumer-project build where the backend's `Program.cs` isn't in the
compilation, or a `JsonStringEnumConverter` registered through an indirection the
detector can't trace, such as copying converters from a shared `JsonSerializerOptions`
in a loop) — pin it explicitly:

```yaml
serialization:
  rest:
    propertyNaming: camelCase   # asWritten | camelCase | PascalCase | snake_case | kebab-case | SCREAMING_SNAKE_CASE
    enumNaming: camelCase       # the same values
    defaultIgnoreCondition: whenWritingNull   # never | whenWritingNull | whenWritingDefault
```

Precedence is **config override > detector > framework default**, independently for
`propertyNaming` and `enumNaming`. Setting `propertyNaming` forces the emitted property
casing regardless of what detection would infer. Setting `enumNaming` forces **string**
enum emission (not numeric) with that casing, regardless of whether the detector found a
`JsonStringEnumConverter` registration — pinning a naming policy is itself the signal
that the enum is meant to be a string on the wire. The values are matched without regard to
case, `_` and `-` (`snake_case`, `snakeCase` and `SnakeCase` are the same). Either override suppresses the "no
JSON registration detected" fallback warning for the REST surface. Leaving a key unset
keeps detection unchanged for it. `defaultIgnoreCondition` is the serializer's
`DefaultIgnoreCondition`: it decides which response fields are optional (see
[Optional fields](#optional-fields)), wins over detection in the same way, and does not
suppress that warning, because it says nothing about names. Scope is REST only — `serialization.signalR.*` is
parsed and validated but not yet applied to generated output.

## Stale files and `.signweave-manifest.json`

Every run writes `.signweave-manifest.json` into the output folder. It lists the files the run generated. The next run deletes the files that the previous manifest lists but that it no longer generates, for example the composable of a controller you excluded, or `hub-client.ts` after the last hub is gone. It also deletes directories that such a deletion leaves empty. The CLI prints `deleted <path>`; MSBuild logs it.

- Files the manifest doesn't list are never touched, so hand-written files can live next to generated ones.
- The first run into a folder without a manifest deletes nothing. Files left over from an earlier version stay until you delete them once.
- If a stale file can't be deleted (e.g. it is locked), the run reports it and keeps it in the manifest, so the next run tries again.
- Commit the manifest if you commit the generated files.

## Targets at a glance

| Target | Output | Runtime deps |
|---|---|---|
| `typescript` | `schema.ts`, `rest-client.ts`, `runtime/http-adapter.ts`, `runtime/http-client.ts`; `hub-client.ts` when the backend has hubs | `@microsoft/signalr` (only with hubs) |
| `vue` | All of the above + `composables/use<Resource>Client.ts` (unless `restWrappers: false`) / `composables/use<Hub>Hub.ts` | `vue@^3`, `@microsoft/signalr` (only with hubs) |
| `react` | All of the TS output + `hooks/use<Resource>Client.ts` (unless `restWrappers: false`) / `hooks/use<Hub>Hub.ts` | `react@^18`, `@microsoft/signalr` (only with hubs) |
| `dotnet` | A complete `*.Client.csproj` targeting `netstandard2.0` + `net8.0` + `net10.0` | `Microsoft.AspNetCore.SignalR.Client` (transitively) |

## Troubleshooting

**The MSBuild task reports "BackendProject not found" with a path that looks relative.**
The `Include=` path is resolved relative to the project that has the `SignWeaveBackend` item. If your backend lives two directories up, use `..\..\Backend\Backend.csproj`. The message shows the path as it is written in the item.

**The task logs a warning that it couldn't detect a JSON registration for a surface.**
That is warning `SW1001`. SignWeave reads the backend's source for the calls that register a JSON serializer: `AddControllers`, `AddControllersWithViews`, `AddMvc` or `AddJsonOptions` for REST, `AddSignalR` or `AddJsonProtocol` for SignalR. When it finds none for a surface the backend has, it takes the names as they are written in C# and warns, and the client's property names are then most likely wrong. This happens when the registration is in another project than the one `--project` names. For REST, pin the policies with `serialization.rest.propertyNaming` and `serialization.rest.enumNaming` in `signweave.yaml` (see [Forcing the REST JSON options](#forcing-the-rest-json-options-escape-hatch)). For SignalR there is no override that takes effect yet (#62). See also [ADR 0009](adr/0009-enum-naming-from-programcs.md) and [ADR 0015](adr/0015-json-detector-framework-defaults.md).

**`signweave.yaml` fails to parse.**
YAML is strict about indentation and the space after `:`. The CLI prints the parser's message (`error: Failed to parse signweave.yaml: …`) and exits with 1; the message names what the parser expected, not the line. A key that is spelled wrongly is not a parse error: it is warning `SW5001`, with a suggestion.

## Where next

- **[pitfall-reference.md](pitfall-reference.md)** — where a client's types typically differ from the wire, and what SignWeave does about each case.
- **[adr/README.md](adr/README.md)** — architecture decisions, numbered and dated.
- **[CONTRIBUTING.md](../CONTRIBUTING.md)** — dev setup, commits, ADRs.
- **`samples/SampleBackend/`** — a working restaurant/order backend with REST + SignalR + polymorphic payments, and **`samples/SampleAuthBackend/`**, a small backend with bearer-token authentication. The whole generated output for both is kept as snapshots by the tests.
