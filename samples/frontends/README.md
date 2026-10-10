# SignWeave Sample Frontends

Four client apps, one backend. Each implements the same five screens (Restaurants → Details → Checkout → Order Tracking → Orders) against `../SampleBackend/`, using a SignWeave-generated client.

| Frontend | Target | Generation path |
|---|---|---|
| [blazor/](blazor/README.md) | `dotnet` | `client-shim/Client.csproj` (MSBuild) |
| [vanilla-ts/](vanilla-ts/README.md) | `typescript` | `Client.csproj` (MSBuild) |
| [vue/](vue/README.md) | `vue` | `signweave generate` (CLI) |
| [react/](react/README.md) | `react` | `signweave generate` (CLI) |

## Running

1. Start the backend (pinned to `http://localhost:5080`):

   ```bash
   dotnet run --project ../SampleBackend
   ```

2. Pick a frontend and follow its README.

## Visual parity

Colours, spacing, typography, and badge colours are captured in [`../../docs/samples-style-tokens.md`](../../docs/samples-style-tokens.md). All four frontends mirror them so only the tech stack underneath changes.
