# ADR 0015: JSON/enum detector defaults mirror ASP.NET framework defaults

Date: 2026-06-29
Status: Accepted
Amends: ADR-0009 (enum naming from Program.cs)

## Context

`JsonOptionsDetector` reads explicit serialization config from `AddJsonOptions` / `AddJsonProtocol` lambdas. When nothing explicit is found it falls back to `NamingConvention.AsWritten` (PascalCase), and `TypeGraphWalker.BuildEnum` always emits string enums.

Neither fallback matches how ASP.NET actually behaves when a backend relies on framework defaults:
- ASP.NET MVC (`AddControllers`) and SignalR both initialise their JSON options with `JsonSerializerDefaults.Web`, i.e. **camelCase** property names — even with no explicit `PropertyNamingPolicy`.
- `System.Text.Json` serialises enums as **numbers** unless a `JsonStringEnumConverter` is registered.

So for any standard backend without explicit JSON config, SignWeave currently generates PascalCase properties and string enums — a silent wire mismatch. This changes adapter output defaults, hence an ADR.

## Decision

Make the *absence* of explicit config resolve to the framework default, not `AsWritten`:
- **Property naming:** default to **camelCase** for a surface whose registration is present (`AddControllers`/`AddJsonOptions` for REST; `AddSignalR`/`AddJsonProtocol` for SignalR). Explicit `PropertyNamingPolicy` and `[JsonPropertyName]` still win.
- **Enums:** when no `JsonStringEnumConverter` is detected for a surface, emit **numeric** enums (`IntegerEnumWireFormat`); a detected converter still selects string enums with its naming.

An explicit `signweave.yaml` `serialization.*` override wins over detection and over the framework default (escape hatch retained). When this record was written the override was not wired up. Since then `serialization.rest.*` is applied (#5, #37; `defaultIgnoreCondition` came with ADR 0033). `serialization.signalR.*` is parsed and validated but not applied yet, and hub payloads are typed with the REST settings (#62).

## Consequences

- Generated clients are wire-correct by default against conventional ASP.NET backends — no per-backend config required to get casing/enums right.
- The existing-but-unreachable `IntegerEnumWireFormat` emit path becomes reachable.
- Behaviour change for any existing consumer that relied on the `AsWritten`/string-enum fallback; at alpha this is a correctness fix, not a regression.
- Coordinates with the alpha.2 `JsonOptionsDetector` work on the same branch (different function); the existing `Falls_Back_To_AsWritten_…` test is updated to assert the new defaults.
