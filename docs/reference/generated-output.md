[Documentation](../README.md) › Reference

# Generated output

What a run writes, per adapter, and how files that are no longer generated are removed ([ADR 0024](../adr/0024-generated-output-lifecycle.md)).

## Adapters at a glance

| Adapter | Output | What your project needs |
|---|---|---|
| `typescript` | `schema.ts`; `rest-client.ts`, `runtime/http-adapter.ts` and `runtime/http-client.ts` when the target has a REST client; `hub-client.ts` when the backend has hubs; `client.ts`, the entry point, when it has either | `@microsoft/signalr` (only with hubs) |
| `vue` | All of the above + `composables/use<Backend>Client.ts` / `composables/use<Resource>Client.ts` (unless `restWrappers: false`) / `composables/use<Hub>Hub.ts`; `queries.ts` with `tanstackQuery: true` | `vue` 3, `@microsoft/signalr` (only with hubs), `@tanstack/vue-query` 5.100.11 or later (only with `tanstackQuery: true`) |
| `react` | All of the TS output + `hooks/use<Backend>Client.ts` / `hooks/use<Resource>Client.ts` (unless `restWrappers: false`) / `hooks/use<Hub>Hub.ts`; `queries.ts` with `tanstackQuery: true` | `react` 18 or later, `@microsoft/signalr` (only with hubs), `@tanstack/react-query` 5.100.11 or later (only with `tanstackQuery: true`) |
| `dotnet` | A complete `*.Client.csproj` targeting `netstandard2.0` + `net8.0` + `net10.0` | Nothing: the generated project references its packages itself ([The .NET client](dotnet-client.md#what-the-project-needs)) |

## The files

**`typescript`**

| File | Contents |
|---|---|
| `schema.ts` | The types: interfaces, unions, enums. |
| `rest-client.ts` | Per controller an interface `<Controller>Client` and a factory `create<Controller>Client(adapter)`. |
| `hub-client.ts` | Per hub an interface `<Hub>HubClient` and a factory `create<Hub>HubClient(connection)`. Only when the backend has hubs. |
| `runtime/http-adapter.ts` | The `HttpAdapter` contract, `RequestOptions`, `FileResponse`, the arm types of a result (`ApiResponse`, `UnexpectedResponse`, …), `ok`, `expectStatus`, `isErrorOf`, `ApiError`, and the helpers the client uses ([Taking a result apart](responses.md#taking-a-result-apart-typescript)). |
| `runtime/http-client.ts` | `createHttpAdapter`, the [adapter SignWeave ships](http-adapter.md). |
| `client.ts` | The [entry point](typescript-client.md): `create<Backend>Client(options)`, its options, and `SharedHub`. Where the backend has REST it also exports `ok`, `expectStatus`, `isErrorOf`, `ApiError` and the arm types. It imports `@microsoft/signalr` only when the backend has hubs. |

**`vue`** and **`react`** add the entry point's provide/inject (`composables/use<Backend>Client.ts`: the plugin, `provide<Backend>Client`, `use<Backend>Client`) or context (`hooks/use<Backend>Client.ts`: `<Backend>ClientProvider`, `use<Backend>Client`), and one wrapper per controller and per hub: `composables/use<Controller>Client.ts` and `composables/use<Hub>Hub.ts` for Vue, `hooks/…` with the same names for React. The REST wrappers can be switched off ([`restWrappers`](configuration.md#vue-and-react)).

With [`tanstackQuery: true`](configuration.md#vue-and-react), both also write **`queries.ts`**, and `client.ts` exports it. It holds `create<Backend>Queries(client)`, `use<Backend>Queries()`, the type `<Backend>Queries`, and one `<Controller><Action>Variables` type per mutation with parameters. Each controller has `keys`, `queries` and `mutations` ([Use TanStack Query](../guides/tanstack-query.md)). It is the only file that imports TanStack, and it is written only when the backend has REST controllers.

**`dotnet`**

| File | Contents |
|---|---|
| `<RootNamespace>.csproj` | The project, for `netstandard2.0`, `net8.0` and `net10.0`. |
| `<Name>Client.cs` | The [façade](dotnet-client.md): `<Name>Client`, `I<Name>Client` and its `Rest` and `Hubs` groups. |
| `Options/<Name>ClientOptions.cs`, `Extensions/…` | The options, and `Add<Name>Client` for dependency injection. |
| `Contracts.cs` | The types, as records and enums. |
| `Rest/RestClients.cs`, `Hubs/HubClients.cs` | The clients per controller and per hub, and the result records. |
| `FileResponse.cs`, `Forms.cs` | Only for a backend with downloads, or with form uploads. |
| `Internal/PascalCaseNamingPolicy.cs` | Only for a backend whose names are PascalCase by a policy of its own (`propertyNaming` or `enumNaming: PascalCase`, [Serialization](serialization.md)). |
| `Internal/…`, `Directory.Build.props`, `NuGet.config`, `README.md` | Polyfills for `netstandard2.0`, build settings that keep the project independent of the folder it is in, and a README for the client's users. |

- **A generated file starts with a line that names the SignWeave version.** It has no timestamp: the same input gives the same bytes, with LF line endings on every operating system.
- **A file without content is not generated.** A backend without hubs has no `hub-client.ts`, and a controller or hub without anything a client can call gets no client. A target without a REST client (a backend with hubs only, or every controller excluded) has no `rest-client.ts` and no `runtime/` folder, and no `Rest/RestClients.cs` in .NET. The .NET client keeps `Hubs/HubClients.cs` and the façade's `Rest` and `Hubs` groups in any case ([ADR 0024](../adr/0024-generated-output-lifecycle.md)).
- **Do not edit generated files.** The next run overwrites them. Hand-written files can live in the same folder.

## Stale files and `.signweave-manifest.json`

Every run writes `.signweave-manifest.json` into the output folder. It lists the files the run generated. The next run deletes the files that the previous manifest lists but that it no longer generates, for example the composable of a controller you excluded, or `hub-client.ts` after the last hub is gone. It also deletes directories that such a deletion leaves empty. The CLI prints `deleted <path>`; MSBuild logs it.

- Files the manifest doesn't list are never touched, so hand-written files can live next to generated ones.
- The first run into a folder without a manifest deletes nothing. Files left over from an earlier version stay until you delete them once.
- If a stale file can't be deleted (e.g. it is locked), the run reports it and keeps it in the manifest, so the next run tries again.
- Commit the manifest if you commit the generated files.
