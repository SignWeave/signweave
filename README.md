# SignWeave

> **Typed REST and SignalR clients, generated from your ASP.NET source — one type graph, many targets.**

[![CI](https://github.com/SignWeave/signweave/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/SignWeave/signweave/actions/workflows/ci.yml)
[![Samples E2E](https://github.com/SignWeave/signweave/actions/workflows/samples-e2e.yml/badge.svg?branch=main)](https://github.com/SignWeave/signweave/actions/workflows/samples-e2e.yml)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)

> **Status: alpha — `v1.0.0-alpha.9`.** The packages are in this repository's GitHub Packages registry, not on nuget.org; see [Getting the packages](docs/quickstart.md#getting-the-packages). Pre-release: the API surface and generator output may still change in incompatible ways before `1.0.0` (see the BREAKING section of the [CHANGELOG](CHANGELOG.md)). Bug reports and feedback welcome.

---

## Why this exists

If you build a web app with ASP.NET on the backend and a TypeScript client on the frontend — plus maybe a mobile client, or a second .NET service that talks to the first — you've probably hit some of these:

- Your `Player?` on the server lands as `Player | null` in one TS output but `Player?` (= `undefined`) in another, and you can't remember which matches the wire.
- `[JsonPolymorphic]` works beautifully in OpenAPI-based generators, but your SignalR type generator silently drops the discriminator. At runtime, good luck telling a `TextContent` from an `ImageContent`.
- Your enum is `JsonStringEnumConverter(JsonNamingPolicy.CamelCase)` on the wire, but every TS generator emits PascalCase strings. `msg.kind === "Text"` is `false`, always, and the typechecker is fine with it.
- `DateOnly` crashes your type generator. `DateTime?` may or may not be `null` depending on which tool you use. `List<string?>` loses its nulls entirely.
- Types used only in SignalR payloads aren't in your OpenAPI spec, so they silently go missing in any OpenAPI-based client.

Every one of these is a real, reproducible pitfall we measured in a spike against the most popular existing tools. See **[pitfall-reference.md](docs/pitfall-reference.md)** for the full audit.

SignWeave is an attempt to solve all of them in one coherent tool — by reading your C# source directly (not the OpenAPI spec), building a rigorous intermediate representation, and emitting correct client code for multiple targets.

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

All four targets below are implemented and tested end-to-end against the SampleBackend:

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

- OpenAPI / AsyncAPI as input format — SignWeave reads C# directly.
- Code that consumes non-ASP.NET backends (use something OpenAPI-based for that).
- gRPC, GraphQL, or non-SignalR WebSockets.
- Runtime auth, reconnect strategies, or other connection-management opinions — you bring your own.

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

public interface IChatReceiver { Task OnMessage(RichContent content); }

public class ChatHub : Hub<IChatReceiver>
{
    public Task Send(RichContent content) => Clients.All.OnMessage(content);
}
```

SignWeave emits (TypeScript):

```typescript
// schema.ts
export type Player = {
    id: string;
    name: string;
    nickname: string | null;     // wire-accurate: null, not undefined
};

export type RichContent =
    | { $type: "text"; body: string }
    | { $type: "image"; url: string; width: number; height: number };

// hub-client.ts
export interface ChatHubClient {
    send(content: RichContent): Promise<void>;
    onMessage(handler: (content: RichContent) => void): () => void;
}

export function createChatHubClient(connection: HubConnection): ChatHubClient { /* ... */ }
```

Narrowing on `content.$type` works. Nullability is wire-accurate. The same IR emits a matching `netstandard2.0`/`net8.0`/`net10.0` multi-targeted .NET client with the same semantics.

## Getting involved

Right now, the most useful things to do:
- Share real-world DTO patterns that trip up existing generators — especially edge cases around nullability, polymorphism, enum serialization, or generic types. Issues welcome.
- Read the **[pitfall-reference.md](docs/pitfall-reference.md)** and tell us if your pain points aren't covered there.
- Star the repo to follow release progress.

See [CONTRIBUTING.md](CONTRIBUTING.md) for dev-setup, commit conventions, and the ADR workflow.

## Prior art

SignWeave exists because we hit the limits of these very good tools while trying to cover the REST + SignalR combination:

- [**openapi-typescript**](https://github.com/openapi-ts/openapi-typescript) — excellent for REST when OpenAPI is your source of truth, but doesn't see SignalR types.
- [**TypedSignalR.Client.TypeScript**](https://github.com/nenoNaninu/TypedSignalR.Client.TypeScript) and [**Tapper**](https://github.com/nenoNaninu/Tapper) — typed SignalR clients for TypeScript, but limited handling of polymorphism, enum naming policies, and some .NET types.
- [**NSwag**](https://github.com/RicoSuter/NSwag) — covers REST thoroughly, and the library that inspired parts of SignWeave's extractor design.

Each solves part of the puzzle. SignWeave is designed to cover the union.

## License

MIT. See [LICENSE](LICENSE).
