# ADR 0009: Enum naming policy is detected by parsing `Program.cs`

Date: 2026-04-18
Status: Accepted

## Context

ASP.NET Core's `JsonStringEnumConverter` honours a `JsonNamingPolicy` (camelCase, snake_case, etc.), but the configuration lives in `Program.cs`'s `AddJsonOptions(...)` (REST) and `AddJsonProtocol(...)` (SignalR) call chains — not in any attribute on the enum itself. Existing TypeScript generators that read only the C# enum metadata emit the C# names verbatim, producing the silent mismatch of the [pitfall reference](../pitfall-reference.md#2-enum-values-are-written-with-the-converters-naming-policy): the TypeScript checker permits `message.kind === "Text"`, but the wire actually sends `{"kind": "text"}`, so the comparison is permanently false.

## Decision

A `JsonOptionsDetector` analyser parses `Program.cs` for the standard ASP.NET configuration patterns (`AddControllers().AddJsonOptions(...)` and `AddSignalR().AddJsonProtocol(...)`) and extracts the chosen `JsonNamingPolicy` plus the enum-converter setup. The detected policy is recorded in the IR per surface (REST vs SignalR may differ) as `StringEnumWireFormat(Naming)`. Adapters emit the wire-form names, not the C# names.

When detection fails (configuration split across multiple files, hidden behind helper methods, or constructed conditionally), the generator emits a build warning and falls back to the per-surface defaults. Users can override via `signweave.yaml`'s `serialization.{rest,signalR}.enumNaming`.

## Consequences

- Easier: this pitfall is eliminated for projects using the standard ASP.NET configuration pattern; no developer ceremony required on the C# side; the generated TypeScript types match the wire shape exactly.
- Harder: the analyser must recognise the standard call patterns; codebases with non-standard configuration paths require the user to know about the `signweave.yaml` override.
- Risky: silent detection failures would re-introduce this pitfall. Mitigated by always emitting a build warning when detection falls back to defaults, so the user gets a clear signal that they need to either refactor the configuration or set the override.
