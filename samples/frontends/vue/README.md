# SignWeave Sample — Vue 3 Frontend

A Vue 3 frontend implementing five screens (Restaurants → Details → Checkout → Order Tracking → Orders History) against [`../../SampleBackend`](../../SampleBackend/README.md), using a SignWeave-generated client.

## Prerequisites

- **.NET 10 SDK** — to run the sample backend and the generator
- **Node.js 20.19 or later, or 22.12 or later** — for the Vite dev server (Vite 8)
- **SignWeave CLI**, installed globally. Build it from this checkout, from the repository root, as the E2E workflow does:
  ```bash
  dotnet pack src/SignWeave.Cli -c Release -o ./local-feed /p:Version=1.0.0-local
  dotnet tool install -g SignWeave.Cli --version 1.0.0-local --add-source ./local-feed --configfile eng/ci-tool-nuget.config
  ```
  A released CLI works as well. It comes from GitHub Packages and has to be installed from outside the checkout (see [Getting the packages](../../../docs/reference/cli-and-msbuild.md#getting-the-packages)). The `gen-client` script generates strictly (`--warnings-as-errors` with the accepted warnings in `../../SampleBackend/signweave.warnings-baseline`, see `docs/diagnostics.md`), which needs SignWeave 1.0.0-alpha.3 or later.

> **Inside the SignWeave repo?** If you do not have the global tool installed you can substitute the `signweave generate` invocation with `dotnet run --project ../../../src/SignWeave.Cli -- generate ...`. See the `gen-client` script in `package.json` for the exact arguments.

## Running

1. Start the backend (pinned to `http://localhost:5080`):

   ```bash
   dotnet run --project ../../SampleBackend
   ```

2. In a separate terminal, install dependencies and start the dev server:

   ```bash
   npm install
   npm run dev
   ```

   The `npm run dev` command automatically runs `gen-client` first (via the `predev` hook), which generates the typed client into `src/generated/`.

3. Open [http://localhost:5174](http://localhost:5174).

## Generated client

The client lives in `src/generated/` and is **gitignored** — it is regenerated on every `dev`/`build` run via the `predev`/`prebuild` hooks. To regenerate it manually:

```bash
npm run gen-client
```

This calls `signweave generate --project ../../SampleBackend/SampleBackend.csproj --config ../signweave.yaml --target vue-app`. `vue-app` is a consumer in [`../signweave.yaml`](../signweave.yaml) that uses the `vue` adapter and writes to `src/generated`. The run emits:

- `schema.ts` — all shared types
- `rest-client.ts` — one client per controller: `RestaurantsClient`, `OrdersClient` and `FilesClient`, and `ItemsClient` and `PingClient`, which the app does not use
- `hub-client.ts` — `OrderTrackingHubClient`
- `runtime/http-adapter.ts` — the `HttpAdapter` interface
- `runtime/http-client.ts` — `createHttpAdapter`, the adapter on `fetch` that the client of `client.ts` sends through
- `client.ts` — `createSampleBackendClient`, the entry point that `src/main.ts` creates once
- `queries.ts` — the TanStack Query building blocks (`tanstackQuery: true` in `../signweave.yaml`); `src/views/Orders.vue` uses them through `useSampleBackendQueries()`, which `client.ts` exports
- `composables/useSampleBackendClient.ts` — the plugin that provides the client to the app, and `useSampleBackendClient()`, which `src/views/Restaurants.vue` calls
- `composables/use<Controller>Client.ts` — one Vue composable per controller, wrapping its REST client of the provided client; `Restaurant.vue`, `Checkout.vue` and `Order.vue` use these
- `composables/useOrderTrackingHub.ts` — the state of the provided client's shared hub connection, which outlives the page
- `.signweave-manifest.json` — the list of generated files, from which the next run knows what to delete

## Type check

```bash
npm run typecheck
```

`vue-tsc` checks the scripts and the templates against the client in `src/generated/`, so run `npm run gen-client` first. `npm run test:e2e` runs both before the browser tests; `vite build` does not type-check. The script names `tsconfig.app.json` and `tsconfig.node.json`, because `tsconfig.json` only refers to them: `vue-tsc --noEmit` without `-p` checks no file.

## CLI vs. MSBuild generation paths

SignWeave supports two generation paths:

- **CLI path** (this frontend): `signweave generate` runs as an npm pre-hook. Works with any npm-first toolchain; requires the `SignWeave.Cli` global tool.
- **MSBuild path** (`vanilla-ts` and `blazor` frontends): a `Client.csproj` generates during `dotnet build`. Outside this repository it does so with the `SignWeave.Build` package, whose task runs inside the build. Inside this repository it runs the CLI from source instead (see those READMEs).

Both paths are described in [CLI and MSBuild](../../../docs/reference/cli-and-msbuild.md); [Getting started](../../../docs/getting-started.md) shows the first steps with a generated client.
