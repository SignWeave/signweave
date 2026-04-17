# SignWeave

> **Typed REST and SignalR clients, generated from your ASP.NET source — one type graph, many targets.**

<!-- Future badges (once published):
[![NuGet](https://img.shields.io/nuget/v/SignWeave.Cli.svg)](https://www.nuget.org/packages/SignWeave.Cli)
[![CI](https://github.com/signweave/signweave/actions/workflows/ci.yml/badge.svg)](https://github.com/signweave/signweave/actions)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)
-->

> ⚠️ **Status: design phase, pre-alpha.** No packages are published yet. The code in this repo is being scaffolded. Watch the repo or check back later if you're here for a working release.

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
  client  hooks hooks  (NS2.0 + net8.0)
```

Single source of truth, one typed output per target, explicit opt-in and opt-out via `[ClientInclude]`/`[ClientExclude]` attributes or a `signweave.yaml` config file.

## Targets in v1

- **TypeScript** base client (REST + SignalR, uses `@microsoft/signalr`)
- **Vue 3 composables** that layer on the TS client
- **React 18+ hooks** that layer on the TS client
- **.NET**, multi-targeted to `netstandard2.0` (for .NET Framework consumers) and `net8.0` (modern)

All targets draw from one IR, so changing a DTO on the server surfaces as a compile error or typecheck error in every client.

## Targets after v1 (in priority order)

- Angular services (RxJS Observables)
- Python (pydantic + httpx + signalrcore)
- Go (net/http + community SignalR client)
- SignalR streaming (`IAsyncEnumerable<T>`, `ChannelReader<T>`)
- Minimal APIs as an input source
- Dart (Flutter), Kotlin (Android + KMP), Swift (iOS)

## What's not in scope

- OpenAPI / AsyncAPI as input format — SignWeave reads C# directly.
- Code that consumes non-ASP.NET backends (use something OpenAPI-based for that).
- gRPC, GraphQL, or non-SignalR WebSockets.
- Runtime auth, reconnect strategies, or other connection-management opinions — you bring your own.

## Current state

SignWeave is in the design phase. The architecture has been reviewed against a measured set of pitfalls in existing tools — see **[pitfall-reference.md](docs/pitfall-reference.md)** for the full audit.

Phase 0 (scaffold + sample backend) and Phase 1 (Roslyn extractor + TypeScript adapter) are the active build surface. Follow the repo or watch releases to be notified when the first usable pre-release lands. Contributor-facing documentation (architecture overview, adapter-authoring guide) will land alongside the first alpha.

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

Narrowing on `content.$type` works. Nullability is wire-accurate. The same IR emits a matching `netstandard2.0`/`net8.0` multi-targeted .NET client with the same semantics.

## Getting involved

Right now, the most useful things to do:
- Share real-world DTO patterns that trip up existing generators — especially edge cases around nullability, polymorphism, enum serialization, or generic types. Issues welcome.
- Read the **[pitfall-reference.md](docs/pitfall-reference.md)** and tell us if your pain points aren't covered there.
- Star the repo to follow release progress.

Once Phase 0 lands (scaffold + sample backend), contributions of test cases, adapter improvements, or second-generation IR enhancements will be welcome. A proper `CONTRIBUTING.md` will land alongside the first alpha.

## Prior art

SignWeave exists because we hit the limits of these very good tools while trying to cover the REST + SignalR combination:

- [**openapi-typescript**](https://github.com/openapi-ts/openapi-typescript) — excellent for REST when OpenAPI is your source of truth, but doesn't see SignalR types.
- [**TypedSignalR.Client.TypeScript**](https://github.com/nenoNaninu/TypedSignalR.Client.TypeScript) and [**Tapper**](https://github.com/nenoNaninu/Tapper) — typed SignalR clients for TypeScript, but limited handling of polymorphism, enum naming policies, and some .NET types.
- [**NSwag**](https://github.com/RicoSuter/NSwag) — covers REST thoroughly, and the library that inspired parts of SignWeave's extractor design.

Each solves part of the puzzle. SignWeave is designed to cover the union.

## License

MIT. See [LICENSE](LICENSE).
