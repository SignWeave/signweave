# SignWeave Sample — React 18+ Frontend

A React 18+ frontend implementing five screens (Restaurants → Details → Checkout → Order Tracking → Orders History) against [`../../SampleBackend`](../../SampleBackend/README.md), using a SignWeave-generated client.

## Prerequisites

- **.NET 10 SDK** — to run the sample backend and the generator
- **Node.js 20.19 or later, or 22.12 or later** — for the Vite dev server (Vite 8)
- **SignWeave CLI**, installed globally. Build it from this checkout, from the repository root, as the E2E workflow does:
  ```bash
  dotnet pack src/SignWeave.Cli -c Release -o ./local-feed /p:Version=1.0.0-local
  dotnet tool install -g SignWeave.Cli --version 1.0.0-local --add-source ./local-feed --configfile eng/ci-tool-nuget.config
  ```
  A released CLI from nuget.org works as well, from 1.0.0-beta.3 on (see [Getting the packages](../../../docs/reference/cli-and-msbuild.md#getting-the-packages)). The `gen-client` script generates strictly (`--warnings-as-errors` with the accepted warnings in `../../SampleBackend/signweave.warnings-baseline`, see `docs/diagnostics.md`).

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

3. Open [http://localhost:5175](http://localhost:5175).

## Generated client

The client lives in `src/generated/` and is **gitignored** — it is regenerated on every `dev`/`build` run via the `predev`/`prebuild` hooks. To regenerate it manually:

```bash
npm run gen-client
```

This calls `signweave generate --project ../../SampleBackend/SampleBackend.csproj --config ../signweave.yaml --target react-app`. `react-app` is a consumer in [`../signweave.yaml`](../signweave.yaml) that uses the `react` adapter and writes to `src/generated`. The run emits:

- `schema.ts` — all shared types
- `rest-client.ts` — one client per controller: `RestaurantsClient`, `OrdersClient`, and `FilesClient`, `ItemsClient` and `PingClient`, which the app does not use
- `hub-client.ts` — `OrderTrackingHubClient`
- `runtime/http-adapter.ts` — the `HttpAdapter` interface
- `runtime/http-client.ts` — `createHttpAdapter`, the adapter on `fetch` that the client of `client.ts` sends through
- `client.ts` — `createSampleBackendClient`, the entry point that `src/main.tsx` creates once
- `queries.ts` — the TanStack Query building blocks (`tanstackQuery: true` in `../signweave.yaml`); `src/pages/Orders.tsx` uses them through `useSampleBackendQueries()`, which `client.ts` exports
- `hooks/useSampleBackendClient.ts` — `SampleBackendClientProvider`, which provides the client to the app, and `useSampleBackendClient()`
- `hooks/use<Controller>Client.ts` — one hook per controller, returns the REST client of the provided client
- `hooks/useOrderTrackingHub.ts` — the state of the provided client's shared hub connection, which outlives the page, returns `{ state, error, client, start, stop }`
- `.signweave-manifest.json` — the list of generated files, from which the next run knows what to delete

## CLI vs. MSBuild generation paths

SignWeave supports two generation paths:

- **CLI path** (this frontend): `signweave generate` runs as an npm pre-hook. Works with any npm-first toolchain; requires the `SignWeave.Cli` global tool.
- **MSBuild path** (`vanilla-ts` and `blazor` frontends): a `Client.csproj` generates during `dotnet build`. Outside this repository it does so with the `SignWeave.Build` package, whose task runs inside the build. Inside this repository it runs the CLI from source instead (see those READMEs).

Both paths are described in [CLI and MSBuild](../../../docs/reference/cli-and-msbuild.md); [Getting started](../../../docs/getting-started.md) shows the first steps with a generated client.

## Notes

- Vite dev server runs on port **5175** (5173 is the vanilla-ts sample, 5174 the Vue sample).
- The `build` script uses `vite build` only (no `tsc -b`), so the build does not type-check. `npm run typecheck` does, against the client in `src/generated/` (run `npm run gen-client` first), and `npm run test:e2e` runs both before the browser tests. The script names `tsconfig.app.json` and `tsconfig.node.json`, because `tsconfig.json` only refers to them: `tsc --noEmit` without `-p` checks no file. The same holds for the Vue samples, with `vue-tsc`. The generated code itself is type-checked under strict settings by the repository's tests.
- React 19 is used (scaffolded by Vite); the generated hooks are compatible with React 18+.
- `<StrictMode>` causes effects to run twice in development. The generated `useOrderTrackingHub` hook is made for that: here it follows the client's shared connection, the cleanup of its effects ends their subscriptions, and a second start joins the one that is under way, so there is one connection.
