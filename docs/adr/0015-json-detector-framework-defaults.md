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

An explicit `signweave.yaml` `serialization.*` override wins over detection and over the framework default (escape hatch retained). When this record was written the override was not wired up. Since then `serialization.rest.*` is applied (#5, #37; `defaultIgnoreCondition` came with ADR 0033). `serialization.signalR.*` is parsed and validated but not applied yet, and hub payloads are typed with the REST settings (#62). (Note: ADR 0036 applies both; a type only hubs use follows the hubs' options.)

## Consequences

- Generated clients are wire-correct by default against conventional ASP.NET backends — no per-backend config required to get casing/enums right.
- The existing-but-unreachable `IntegerEnumWireFormat` emit path becomes reachable.
- Behaviour change for any existing consumer that relied on the `AsWritten`/string-enum fallback; at alpha this is a correctness fix, not a regression.
- Coordinates with the alpha.2 `JsonOptionsDetector` work on the same branch (different function); the existing `Falls_Back_To_AsWritten_…` test is updated to assert the new defaults.

## Addendum: what an explicit policy means, and what cannot be read (#164)

The decision above is about the *absence* of a policy. An explicit one was read for four members of `JsonNamingPolicy` only, and everything else fell through to the default for a found registration, camelCase, without a warning.

- **`null` is a policy decision:** `PropertyNamingPolicy = null` (also `default`, `null!`) means the names as written, and so does a `JsonStringEnumConverter` without a policy or with `null`.
- **Every built-in policy is read:** `CamelCase`, `SnakeCaseLower`, `SnakeCaseUpper`, `KebabCaseLower` and `KebabCaseUpper`. The last one is a new value of the IR's `NamingConvention`, `ScreamingKebabCase` (IR addition); `signweave.yaml` accepts it as `SCREAMING-KEBAB-CASE`, and the .NET client's options get `JsonNamingPolicy.KebabCaseUpper`.
- **A policy that cannot be evaluated is reported, not guessed:** an instance of a class of the backend's own, a variable, a call, a condition. The extractor reads source and does not run it. Warning `SW1003` quotes the expression and names the key that says what the policy does (`serialization.rest.propertyNaming`, `serialization.rest.enumNaming`); the names are taken as written until then, as `SW4003` does for a converter class. The override ends the warning.
  - **SignalR:** nothing is reported for `AddJsonProtocol`. Its policies are applied to nothing yet, and neither are its keys (#62). (Note: since ADR 0036 they are, and an unreadable policy there is `SW1003` with the `serialization.signalR` key.)
  - **The HTTP JSON options** (ADR 0025): an unreadable policy there is reported with the same code and is not compared, so `SW1002` does not claim a difference nobody knows of.
- **Only the options that are being configured are read:** an assignment or a `Converters.Add` counts when it starts from the lambda's parameter, from a parameter of the helper the lambda calls, or from a local that holds one of them (`var json = o.JsonSerializerOptions;`). Another `JsonSerializerOptions` that the lambda builds or reaches says nothing about the server's, and used to be read as if it did.
- **`DictionaryKeyPolicy` is not modelled.** It changes the keys of a dictionary the serializer writes, and not the ones it reads (`DictionaryKeyPolicyPremiseTests`). Keys are data: no generated type names them, so there is nothing a client could have wrong. The web defaults have no such policy.
