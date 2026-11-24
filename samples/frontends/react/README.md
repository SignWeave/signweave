# SignWeave Sample — React 18+ Frontend

A React 18+ frontend implementing five screens (Restaurants → Details → Checkout → Order Tracking → Orders History) against the `../SampleBackend`, using a SignWeave-generated client.

## Prerequisites

- **.NET 8 SDK** or later — to run the sample backend
- **Node 20+** — for the Vite dev server
- **SignWeave CLI**, installed globally. Build it from this checkout, from the repository root, as the E2E workflow does:
  ```bash
  dotnet pack src/SignWeave.Cli -c Release -o ./local-feed /p:Version=1.0.0-local
  dotnet tool install -g SignWeave.Cli --version 1.0.0-local --add-source ./local-feed --configfile eng/ci-tool-nuget.config
  ```
  A released CLI works as well. It comes from GitHub Packages and has to be installed from outside the checkout ("Getting the packages" in `docs/quickstart.md`). The `gen-client` script generates strictly (`--warnings-as-errors` with the accepted warnings in `../../SampleBackend/signweave.warnings-baseline`, see `docs/diagnostics.md`), which needs SignWeave 1.0.0-alpha.3 or later.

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

This calls `signweave generate --project ../../SampleBackend/SampleBackend.csproj --config ../signweave.yaml --target react-app`. `react-app` is a consumer in [`../signweave.yaml`](../signweave.yaml) that uses the `react` adapter and writes to `src/generated`. The run emits:

- `schema.ts` — all shared types
- `rest-client.ts` — `RestaurantsClient`, `OrdersClient`
- `hub-client.ts` — `OrderTrackingHubClient`
- `runtime/http-adapter.ts` — the `HttpAdapter` interface
- `runtime/http-client.ts` — `createHttpAdapter`, the adapter on `fetch` that `src/adapter.ts` creates
- `hooks/useRestaurantsClient.ts` — memoised via `useMemo`, returns client instance
- `hooks/useOrdersClient.ts`
- `hooks/useOrderTrackingHub.ts` — manages hub lifecycle via `useEffect` cleanup, returns `{ state, error, client }`

## CLI vs. MSBuild generation paths

SignWeave supports two generation paths:

- **CLI path** (this frontend): `signweave generate` runs as an npm pre-hook. Works with any npm-first toolchain; requires the `SignWeave.Cli` global tool.
- **MSBuild path** (`vanilla-ts` and `blazor` frontends): a `Client.csproj` uses `SignWeave.Build` to trigger generation during `dotnet build`. No separate CLI install needed — the generator runs inside the .NET build pipeline.

For a full comparison and quickstart guide, see [`../../../docs/quickstart.md`](../../../docs/quickstart.md).

## Notes

- Vite dev server runs on port **5174** (5173 is taken by the Vue sample).
- The `build` script uses `vite build` only (no `tsc -b`). TypeScript type-checking is omitted from the build step because `tsc -b` follows imports into `src/generated/` despite the `exclude` in `tsconfig.app.json`, hitting the generator's known type-import gaps. The same trade-off applies to the Vue sample.
- React 19 is used (scaffolded by Vite); the generated hooks are compatible with React 18+.
- `<StrictMode>` causes effects to run twice in development. The generated `useOrderTrackingHub` hook handles this via its `cancelled` flag, preventing duplicate state updates after cleanup.
