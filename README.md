# SignWeave

> **Typed REST and SignalR clients, generated from your ASP.NET source — one model, many targets.**

[![CI](https://github.com/SignWeave/signweave/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/SignWeave/signweave/actions/workflows/ci.yml)
[![Samples E2E](https://github.com/SignWeave/signweave/actions/workflows/samples-e2e.yml/badge.svg?branch=main)](https://github.com/SignWeave/signweave/actions/workflows/samples-e2e.yml)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)

> **Status: beta — `v1.0.0-beta.3`.** A pre-release: the command line, the configuration and the generated code may still change in incompatible ways before `1.0.0` (see the BREAKING sections of the [CHANGELOG](CHANGELOG.md)). The packages are on [nuget.org](https://www.nuget.org/packages/SignWeave.Cli); see [Getting the packages](docs/reference/cli-and-msbuild.md#getting-the-packages). Bug reports and feedback are welcome.

## What it is

SignWeave reads the C# source of an ASP.NET Core backend with Roslyn (its controllers, its SignalR hubs, their types and the way its JSON serializers are configured) and generates typed clients from it:

- **TypeScript**: types, a client per controller and per hub, and an HTTP adapter on `fetch`.
- **Vue 3** and **React**: the TypeScript client plus composables or hooks.
- **.NET**: a class library for `netstandard2.0`, `net8.0` and `net10.0`, with one façade as its way in.

It does not go through an OpenAPI document. That is what lets one model cover REST and SignalR, and describe what is on the wire where a C# declaration alone does not say it: whether a key is `null` or absent, how an enum is written, which statuses an operation answers with. The [pitfall reference](docs/pitfall-reference.md) lists those cases.

## An example

An action of the backend:

<!-- snippet: tests/SignWeave.Docs.Tests/Backend/Notebook.cs#get-note -->
```csharp
[HttpGet("{id:int}")]
public Results<Ok<Note>, NotFound<ProblemDetails>> Get(int id)
    => notes.Get(id) is { } note
        ? TypedResults.Ok(note)
        : TypedResults.NotFound(new ProblemDetails { Title = $"There is no note {id}." });
```

Its controller is under `[Authorize]`. The generated method has a response arm for each status the operation answers with (200, 404, and the 401 of the authentication requirement), each typed with its body, and a catch-all arm for every other status.

TypeScript (the same client is behind the Vue composables and the React hooks):

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/typescript/responses.ts#arms -->
```ts
export async function findNote(notes: NotesClient, id: number): Promise<Note | undefined> {
    const result = await notes.get(id);

    if (result.unexpected) {
        // The catch-all arm: a status the operation does not declare, with the response's text.
        throw new Error(`GET /notes/${id} answered ${result.status}: ${result.body}`);
    }
    switch (result.status) {
        case 200:
            return result.body;                                 // Note
        case 404:
            console.warn(result.body?.title ?? "Not found");    // ProblemDetails, if the 404 has one
            return undefined;
        case 401:
            throw new Error("Sign in first.");
    }
}
```

.NET:

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/dotnet/Responses.cs#arms -->
```csharp
public static async Task<Note?> FindNoteAsync(INotebookClient client, int id)
{
    switch (await client.Rest.Notes.GetAsync(id))
    {
        case NotesGetResult.Ok ok:
            return ok.Value;                                            // Note
        case NotesGetResult.NotFound notFound:
            Console.WriteLine(notFound.Value?.Title ?? "Not found");    // ProblemDetails, if the 404 has one
            return null;
        case NotesGetResult.Unauthorized:
            throw new InvalidOperationException("Sign in first.");
        case NotesGetResult.Unexpected unexpected:
            // The catch-all arm: a status the operation does not declare, with the response's text.
            throw new InvalidOperationException($"GET /notes/{id} answered {unexpected.Status}: {unexpected.Body}");
        default:
            throw new InvalidOperationException();
    }
}
```

Rename or remove a member of `Note` that a caller uses, change the route parameter to a type the caller's value does not fit, or remove a status the caller handles, and after the next run the caller stops compiling until it is adapted. An added member does not break these two callers. An added status lands in the `default:` of the `switch` in .NET. The TypeScript compiler reports it in `findNote` only with `noImplicitReturns`; in a function whose return type does not include `undefined`, `strict` is enough.

These snippets are part of the tests: on every CI run they are compiled against a freshly generated client and run against the backend.

## Getting it

```bash
dotnet tool install -g SignWeave.Cli --version 1.0.0-beta.3
signweave generate --project path/to/Backend.csproj --target typescript --out path/to/frontend/src/generated
```

The backend has to be restored before the first run (`dotnet restore`, or a build, which restores). The tool needs the .NET 10 SDK, which also has to be able to restore and build the backend. `--target` is `typescript`, `vue`, `react` or `dotnet`. While SignWeave is a pre-release, `dotnet tool install` finds it only with `--version` or `--prerelease`. Generation can also run as part of `dotnet build` (`SignWeave.Build`): [Getting started](docs/getting-started.md) has the steps.

## Documentation

Everything is under [`docs/`](docs/README.md):

- **[Getting started](docs/getting-started.md)**: from an existing backend to the first typed call, for TypeScript, Vue, React and .NET.
- **[What SignWeave is for](docs/use-cases.md)**: where it fits, where it does not, and what adopting it costs.
- **[Feature overview](docs/features.md)**: what is supported for which target, what is partial, what is planned.
- **[Frequently asked questions](docs/faq.md)**: short answers, with links to the details.
- **Guides**: [response arms](docs/guides/responses.md), [query objects](docs/guides/query-objects.md), [files](docs/guides/files.md), [hubs](docs/guides/hubs.md), [signing in and bearer tokens](docs/guides/authentication.md), [TanStack Query](docs/guides/tanstack-query.md), [gating CI](docs/guides/ci.md), [moving over step by step](docs/guides/migration.md).
- **[Reference](docs/README.md#reference)**: `signweave.yaml`, the CLI and MSBuild, diagnostics, and how each part of a backend is mapped.
- **[Architecture decision records](docs/adr/README.md)**: why it behaves as it does.

The [`samples/`](samples/frontends/README.md) folder has one small application per target against the same backend, and a fifth, in Vue, that signs in against a second backend and sends a bearer token.

## What it does not do

- It does not read OpenAPI or AsyncAPI, and it does not generate clients for backends that are not ASP.NET Core.
- No gRPC, GraphQL, or WebSockets other than SignalR.
- It does not sign anyone in. The clients send a bearer token you give them and report a 401; where the token comes from is your code. The TypeScript adapter can renew a token after a 401 and repeat the request.
- No retry policy for REST requests, and no reconnect policy other than SignalR's automatic reconnect.
- Minimal APIs and SignalR streaming are not supported yet. The [feature overview](docs/features.md) says what is missing for which target, with the issue where there is one; known bugs and smaller gaps are in the [open issues](https://github.com/SignWeave/signweave/issues).

What comes next is in the milestones and issues of this repository.

## Contributing

Bug reports with a backend snippet that a generated client gets wrong are the most useful contribution right now. [CONTRIBUTING.md](CONTRIBUTING.md) has the development setup, the conventions and the ADR workflow. Report a security problem privately: [SECURITY.md](SECURITY.md) says how.

## Prior art

SignWeave builds on the ideas of tools that each cover one side of an ASP.NET API:

- [**openapi-typescript**](https://github.com/openapi-ts/openapi-typescript): TypeScript types for REST, from an OpenAPI document.
- [**TypedSignalR.Client.TypeScript**](https://github.com/nenoNaninu/TypedSignalR.Client.TypeScript) and [**Tapper**](https://github.com/nenoNaninu/Tapper): typed SignalR clients for TypeScript.
- [**NSwag**](https://github.com/RicoSuter/NSwag): REST clients from OpenAPI, and the library that inspired parts of SignWeave's extractor design.

## License

MIT. See [LICENSE](LICENSE).
