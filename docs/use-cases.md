[Documentation](README.md) › What SignWeave is for

# What SignWeave is for, and what it is not for

This page is for a developer or a team lead who decides whether to use SignWeave. It says where it fits, where it does not, how it compares with the other ways to get a client, and what adopting it costs.

In one sentence: SignWeave reads the C# source of an ASP.NET Core backend (its controllers, its SignalR hubs, their types and the configuration of its JSON serializers) and generates typed clients for TypeScript, Vue, React and .NET.

## Where it fits

**An ASP.NET Core backend with a TypeScript, Vue or React frontend in the same organisation.**
The frontend team has the backend's source, so the client can be generated from it and needs no document in between. The client is typed with what the backend writes on the wire: property names under the naming policy, enums as the serializer writes them, `null` apart from an absent key. Start with [Getting started](getting-started.md); the [pitfall reference](pitfall-reference.md) lists the cases this is about.

**A backend with REST and SignalR, where one type graph has to cover both.**
Controllers and hubs are read into one model. A type that a controller and a hub both use is generated once, and a type that only a hub uses is generated too. The hub's methods and events become typed methods instead of strings. See [Subscribe to a hub](guides/hubs.md) and [Hub clients](reference/hub-clients.md), which also lists what is not read from a hub yet.

**A second .NET service, or a desktop or mobile .NET application, that calls the backend.**
The `dotnet` adapter generates a class library for `netstandard2.0`, `net8.0` and `net10.0` with one façade as its way in. `netstandard2.0` is the target a .NET Framework project references. Three things differ on that target: `DateOnly` and `TimeOnly` are aliases of `DateTime` and `TimeSpan`, the `StatusCode` of an `ApiException` is `null` (read its `Status`, which is always set), and a request body on `GET` cannot be sent from .NET Framework. See [The .NET client](reference/dotnet-client.md).

**A team that wants the client to break at compile time when the backend changes.**
A changed type, route parameter or response status changes the generated code, and a caller that uses what was renamed or removed, or what now has a type its use does not fit, stops compiling until it is adapted. A new member of a response leaves callers compiling, and so does a new status in most cases: it is a new arm, which the TypeScript compiler reports where the caller has to handle every arm, for example with `noImplicitReturns`. In the TypeScript clients a call names its query and header values, as `list({ status: "open" })`: a value the backend renames or removes is a compile error where a call uses it, a new required one is an error at every call, and an optional one that is added next to others leaves the existing calls right ([The parameters of a method](reference/typescript-client.md#the-parameters-of-a-method)). A .NET caller gets the same by naming the arguments. With committed clients, `signweave generate --check` fails a CI run when the backend changed and nobody generated again. See [Gate CI](guides/ci.md).

**A stepwise move from a hand-written client.**
Generated and hand-written files can share a folder, and a target can leave out the controllers the hand-written client still covers. The TypeScript clients send through an HTTP adapter with one required method, so an existing HTTP layer can stay. See [Move to a generated client step by step](guides/migration.md).

**A backend whose OpenAPI document is absent, incomplete or not trusted.**
SignWeave does not read an OpenAPI document; it reads the source the document would be built from. Responses that no action declares are derived from the backend's metadata: the 401 and 403 of authorization, the 400 of `[ApiController]` model validation. What it cannot read exactly is reported as a warning with a stable code, not passed over; the [feature overview](features.md#diagnostics) names the cases that have no warning. See [Responses](reference/responses.md) and [Diagnostics](diagnostics.md).

## Where it does not fit

- **A public API that third parties consume.** They do not have your source, and they use languages and tools of their own. They need a published contract, which is what an OpenAPI document is. SignWeave neither reads nor writes one. It can run next to one: the backend publishes its document for others and generates its own clients with SignWeave.
- **A backend that is not ASP.NET Core.** The extractor reads controllers, hubs and the ASP.NET Core configuration calls. Nothing else is an input.
- **A backend that is not available as source.** The input is the backend's project file (`--project`), which is loaded with MSBuild and read with Roslyn. A compiled assembly or a running service is not enough. Types from projects the backend references are generated; a type from a NuGet package has no client counterpart and is `unknown` in TypeScript and `object` in .NET, with warning `SW4002`.
- **A backend that only has minimal APIs.** Endpoints mapped with `MapGet`, `MapPost` and the like are not read. A backend that has some gets warning `SW2021` once, with their number and the first routes, and no client method for any of them. Controllers and hubs in the same backend are generated as usual.
- **Controllers that are reached through conventional routes** (`MapControllerRoute`). Only attribute routes are read; such an action is left out.
- **gRPC, GraphQL, and WebSockets other than SignalR.**
- **Clients in a language without an adapter.** There are four adapters: `typescript`, `vue`, `react` and `dotnet`. Adapters from outside SignWeave cannot be plugged in yet (#87).
- **Applications that need streaming through the generated client.** A hub method that returns a stream is left out, and a stream parameter is untyped (#80). An action whose signature or attributes show server-sent events (`text/event-stream`) has only its URL in the client, with warning `SW2019`; your code reads the stream ([Streams](reference/responses.md#streams)).
- **Applications that expect the client to bring a retry policy or a sign-in flow.** The clients send the token you give them and report a 401. The TypeScript adapter can renew a token after a 401 and repeat the request once; everything else is your code.

The [feature overview](features.md) lists what is supported, partial or missing, per target, with the issue for a gap where there is one. Read it before you decide: among the rows marked "No" are controller properties bound from the request, rate-limiter rejections as response arms, upload progress and mapping a type to a type of your own.

## How it compares

The table describes kinds of tools, by how they work. The README names [the tools SignWeave builds on](https://github.com/SignWeave/signweave/blob/main/README.md#prior-art).

| | Input | What it covers | Where it is the better choice |
|---|---|---|---|
| **SignWeave** | The C# source of an ASP.NET Core backend and its serializer configuration. | Controllers and SignalR hubs in one model, for TypeScript, Vue, React and .NET. | Backend and clients are in one organisation, the backend is ASP.NET Core with controllers, and the client is to match the wire without a document in between. |
| **Client generators based on OpenAPI** | An OpenAPI document, which the backend produces or someone writes. | The HTTP operations the document describes, for any backend technology and, depending on the tool, many client languages. A SignalR hub is not an HTTP operation, so it is not part of the document. | The API is public, the document is the contract anyway, the backend is not ASP.NET Core, it uses minimal APIs, or a client is needed in a language SignWeave has no adapter for. The client is as exact as the document. |
| **Type generators for SignalR only** | The hub classes and interfaces of the backend. | Hub methods and events. The REST surface needs another tool, with its own copy of the shared types. | The application talks to the backend through hubs only, or its REST client comes from a tool you want to keep. |
| **A hand-written client** | A developer who reads the backend, or its documentation. | Whatever is written, including what no generator reads. | The API is small and changes rarely, or it consists of things SignWeave does not read. Nothing checks it against the backend, so every backend change has to be carried over by hand. |

## What adopting it costs

- **The machine that generates needs the .NET 10 SDK and the backend's source.** The tool and the build task run on .NET 10. A frontend developer who only uses a committed client needs neither.
- **The backend has to be restored before a run.** The generator reads the backend and the projects it references from their source, and their packages from what a restore writes, so a CI job restores or builds the backend first ([What has to exist before a run](reference/cli-and-msbuild.md#what-has-to-exist-before-a-run)).
- **The generated code is committed, or generated in CI.** Committed files show a backend change as a diff in review and can be checked with `--check`; then commit `.signweave-manifest.json` with them. Files that are not committed have to be generated before the client's project builds. Either way works ([Gate CI](guides/ci.md)).
- **It is a pre-release.** The current version is 1.0.0-beta.3. Until 1.0.0 the command line, the configuration and the generated code may change in incompatible ways between versions. Such a change is listed under BREAKING in the [CHANGELOG](https://github.com/SignWeave/signweave/blob/main/CHANGELOG.md), with what to adapt. In practice an update can rename a generated method, change a method's result type or add a warning that fails a strict CI run. Pin the tool's version, and read that section before you update.
- **The generated code brings few dependencies.** It references no SignWeave package. TypeScript, Vue and React: `@microsoft/signalr`, and only when the backend has hubs. Vue and React with `tanstackQuery: true`: also `@tanstack/vue-query` or `@tanstack/react-query` ([Adapters at a glance](reference/generated-output.md#adapters-at-a-glance)). .NET: the packages the generated project references itself ([What the project needs](reference/dotnet-client.md#what-the-project-needs)).
- **The backend may need small changes.** Filters and renames in the source need a reference to `SignWeave.Attributes`. A response SignWeave cannot read from an action's signature needs an annotation, or an entry in the warnings baseline ([Diagnostics](diagnostics.md)).

## See also

- [Feature overview](features.md): the full list, per target.
- [Frequently asked questions](faq.md)
- [Getting started](getting-started.md)
