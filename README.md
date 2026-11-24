# SignWeave

> **Typed REST and SignalR clients, generated from your ASP.NET source — one type graph, many targets.**

[![CI](https://github.com/SignWeave/signweave/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/SignWeave/signweave/actions/workflows/ci.yml)
[![Samples E2E](https://github.com/SignWeave/signweave/actions/workflows/samples-e2e.yml/badge.svg?branch=main)](https://github.com/SignWeave/signweave/actions/workflows/samples-e2e.yml)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)

> **Status: alpha — `v1.0.0-alpha.9`.** The packages are in this repository's GitHub Packages registry, not on nuget.org; see [Getting the packages](docs/quickstart.md#getting-the-packages). Pre-release: the API surface and generator output may still change in incompatible ways before `1.0.0` (see the BREAKING section of the [CHANGELOG](CHANGELOG.md)). Bug reports and feedback welcome.

---

## Why this exists

If you build a web app with ASP.NET on the backend and a TypeScript client on the frontend (plus maybe a mobile client, or a second .NET service that talks to the first), the types on both sides drift apart in ways no compiler reports:

- `string? Nickname` arrives as `"nickname": null`. A client type that says `nickname?: string` describes a key that is absent, which is not what the server sends.
- A `[JsonPolymorphic]` hierarchy needs its discriminator in the client type, for REST responses and for SignalR payloads alike, or nothing can tell a `TextContent` from an `ImageContent`.
- With `JsonStringEnumConverter(JsonNamingPolicy.CamelCase)` the wire has `"text"`, not `"Text"`. A client type built from the C# member names compiles, and `msg.kind === "Text"` is never true.
- Types used only in SignalR payloads are not part of an OpenAPI document, so a generator that reads OpenAPI does not see them.

**[docs/pitfall-reference.md](docs/pitfall-reference.md)** lists these pitfalls and says for each one how SignWeave handles it.

SignWeave reads your C# source directly (not an OpenAPI document), builds one intermediate representation of the types, the REST operations and the hubs, and generates the clients for every target from it.

## How it works

```
┌──────────────────────────────────┐
│  ASP.NET source                  │
│  (Hub<TClient>, Controllers,     │
│   records, enums, JsonOptions)   │
└────────────┬─────────────────────┘
             │  Roslyn
             ▼
┌──────────────────────────────────┐
│  Intermediate Representation     │
│  • types with IsNullable +       │
│    IsRequired as orthogonal axes │
│  • discriminated unions          │
│  • enum wire-format + naming     │
│  • REST routes + SignalR hubs    │
└────┬─────┬─────┬─────┬───────────┘
     │     │     │     │
     ▼     ▼     ▼     ▼
    TS    Vue   React  .NET
  client  hooks hooks  (NS2.0 + net8.0 + net10.0)
```

Single source of truth, one typed output per target, explicit opt-in and opt-out via `[ClientInclude]`/`[ClientExclude]` attributes or a `signweave.yaml` config file.

## Installation

SignWeave ships in two forms. Use whichever fits your workflow. Both come from this repository's GitHub Packages registry: add the package source once, as [Getting the packages](docs/quickstart.md#getting-the-packages) describes.

### As a dotnet tool (CLI)

```bash
dotnet tool install -g SignWeave.Cli --version 1.0.0-alpha.9
signweave generate --project path/to/Backend.csproj --target typescript --out ./src/generated
```

> **Note:** Build the backend solution (and all referenced projects) before running `signweave generate` — the extractor reads referenced DTOs from their compiled assemblies.

Supported targets: `typescript`, `vue`, `react`, `dotnet`.

### As a build-integrated task (MSBuild)

Create a tiny "client shim" csproj next to your backend:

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
      <OutputDir>$(MSBuildProjectDirectory)\generated</OutputDir>
    </SignWeaveBackend>
  </ItemGroup>
</Project>
```

Then `dotnet build` (or your IDE) regenerates the client automatically whenever the backend changes. See [docs/quickstart.md](docs/quickstart.md) for a full walkthrough.

## Targets in v1

All four targets below are implemented and tested end to end against the sample backends:

- **TypeScript** base client (REST + SignalR, uses `@microsoft/signalr`)
- **Vue 3 composables** that layer on the TS client
- **React 18+ hooks** that layer on the TS client
- **.NET**, multi-targeted to `netstandard2.0` (for .NET Framework consumers), `net8.0`, and `net10.0` (modern)

All targets draw from one IR, so changing a DTO on the server surfaces as a compile error or typecheck error in every client.

## Targets after v1 (in priority order)

- Angular services (RxJS Observables)
- Python (pydantic + httpx + signalrcore)
- Go (net/http + community SignalR client)
- SignalR streaming (`IAsyncEnumerable<T>`, `ChannelReader<T>`); until then a hub method that returns a stream is left out of the client (warning `SW3002`) and a stream parameter is untyped (`SW3003`)
- Minimal APIs as an input source
- Dart (Flutter), Kotlin (Android + KMP), Swift (iOS)

## What's not in scope

- OpenAPI / AsyncAPI as input format: SignWeave reads C# directly.
- Code that consumes non-ASP.NET backends (use something OpenAPI-based for that).
- gRPC, GraphQL, or non-SignalR WebSockets.
- Signing in. The clients send a bearer token you give them and report a 401; where the token comes from, and how it is renewed, is your code. Cookie and API-key authentication work through the HTTP adapter (TypeScript) or `ConfigureHttpClient` (.NET), without an option of their own.
- A retry policy for REST requests, and a reconnect policy other than SignalR's automatic reconnect.

## Using the generated clients

How the clients behave is described in [docs/quickstart.md](docs/quickstart.md). In short:

**TypeScript, Vue, React.** A REST client is created per controller and sends its requests through an HTTP adapter. SignWeave generates one on `fetch` (`createHttpAdapter`, [ADR 0034](docs/adr/0034-shipped-http-adapter-options-and-file-response.md)):

```ts
import { createHttpAdapter } from "./generated/runtime/http-client";
import { createPlayersClient } from "./generated/rest-client";

const adapter = createHttpAdapter({
    baseUrl: "https://api.example.com",
    headers: () => ({ Authorization: `Bearer ${session.token}` }),   // asked for every request
    onUnauthorized: () => session.refresh(),                          // true: the request is sent once more
});
const players = createPlayersClient(adapter);
```

A hub client wraps a SignalR `HubConnection` that you build (`createChatHubClient(connection)`). The Vue composables and React hooks (`useChatHub({ url, accessTokenFactory })`) build the connection themselves, with SignalR's automatic reconnect, and hand `accessTokenFactory` to it.

**.NET.** One façade is the way in ([ADR 0012](docs/adr/0012-dotnet-unified-client-facade.md)). It is registered once, owns the `HttpClient` and one connection per hub, and sends the bearer token of `AccessTokenProvider` with REST requests and hub connections:

```csharp
services.AddBackendClient(options =>
{
    options.BaseAddress = new Uri("https://api.example.com/");
    options.AccessTokenProvider = ct => tokens.GetTokenAsync(ct);
});

// later, with IBackendClient injected:
var result = await client.Rest.Players.GetAsync(id);
using var subscription = client.Hubs.Chat.OnMessageReceived((from, content) => Show(from, content));
await client.Hubs.Chat.SendAsync(new TextContent("hello"));    // the first call starts the connection
```

`Backend` stands for the name of your backend project. A hub client reconnects automatically by default and has `StartAsync`, `StopAsync`, `RestartAsync`, `State` and the `OnReconnecting`, `OnReconnected` and `OnClosed` events.

**Results.** An operation that declares one response returns its value, and a status that is not 2xx throws. An operation that declares several (a `Results<Ok<Player>, NotFound>`, or a 401 derived from `[Authorize]`) returns a result with one response arm per status, and every other status in a catch-all arm. Such an operation does not throw for a status ([ADR 0013](docs/adr/0013-multistatus-rest-responses.md)):

```ts
const r = await players.get(id);
if (r.unexpected) throw new Error(`HTTP ${r.status}`);   // a status the operation does not declare
if (r.status === 404) return undefined;
return r.body;                                           // Player
```

```csharp
return await client.Rest.Players.GetAsync(id) switch
{
    PlayersGetResult.Ok ok => ok.Value,
    PlayersGetResult.NotFound => null,
    PlayersGetResult.Unexpected other => throw new InvalidOperationException($"HTTP {other.Status}"),
    _ => throw new InvalidOperationException(),
};
```

## A taste of the output

Given a typical ASP.NET source like:

```csharp
public record Player(Guid Id, string Name, string? Nickname);

[JsonPolymorphic(TypeDiscriminatorPropertyName = "$type")]
[JsonDerivedType(typeof(TextContent), "text")]
[JsonDerivedType(typeof(ImageContent), "image")]
public abstract record RichContent;
public record TextContent(string Body) : RichContent;
public record ImageContent(Uri Url, int Width, int Height) : RichContent;

public interface IChatReceiver { Task MessageReceived(Player from, RichContent content); }

public class ChatHub : Hub<IChatReceiver>
{
    public Task Send(RichContent content) => /* ... */;
}
```

SignWeave emits (TypeScript):

```typescript
// schema.ts
export interface Player {
    id: string;
    name: string;
    nickname: string | null;     // null, as on the wire; not undefined
}

export type RichContent =
    ({ $type: "text" } & TextContent)
    | ({ $type: "image" } & ImageContent);

export interface TextContent {
    body: string;
}

export interface ImageContent {
    url: string;
    width: number;
    height: number;
}

// hub-client.ts
export interface ChatHubClient {
    send(content: RichContent): Promise<void>;

    onMessageReceived(handler: (from: Player, content: RichContent) => void): Unsubscribe;
}

export function createChatHubClient(connection: HubConnection): ChatHubClient { /* ... */ }
```

Narrowing on `content.$type` works, and nullability is what the wire has. The same model gives a .NET client for `netstandard2.0`, `net8.0` and `net10.0`.

## Getting involved

Right now, the most useful things to do:
- Share real-world DTO patterns that a generated client gets wrong, especially edge cases around nullability, polymorphism, enum serialization, or generic types. Issues welcome.
- Read the **[pitfall reference](docs/pitfall-reference.md)** and tell us if your pain points aren't covered there.
- Star the repo to follow release progress.

See [CONTRIBUTING.md](CONTRIBUTING.md) for dev-setup, commit conventions, and the ADR workflow.

## Prior art

SignWeave builds on the ideas of tools that each cover one side of an ASP.NET API:

- [**openapi-typescript**](https://github.com/openapi-ts/openapi-typescript): TypeScript types for REST, from an OpenAPI document.
- [**TypedSignalR.Client.TypeScript**](https://github.com/nenoNaninu/TypedSignalR.Client.TypeScript) and [**Tapper**](https://github.com/nenoNaninu/Tapper): typed SignalR clients for TypeScript.
- [**NSwag**](https://github.com/RicoSuter/NSwag): REST clients from OpenAPI, and the library that inspired parts of SignWeave's extractor design.

SignWeave covers REST and SignalR from one model of the C# source, so a type that both use is generated once.

## License

MIT. See [LICENSE](LICENSE).
