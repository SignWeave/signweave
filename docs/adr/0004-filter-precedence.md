# ADR 0004: Filter precedence is Attribute > Config > Default

Date: 2026-04-18
Status: Accepted

## Context

Three independent surfaces can include or exclude types, members, and operations from generated output: source-level attributes (`[ClientInclude]`, `[ClientExclude]`, `[ClientRename]`), the `signweave.yaml` config file's `include`/`exclude` rules, and SignWeave's built-in defaults (e.g., strip `CancellationToken` parameters, ignore `[FromServices]`, drop properties marked `[JsonIgnore]`).

Without a documented precedence rule, conflicts between these three sources produce surprising results — a type marked `[ClientExclude]` at the source could silently be re-included by a config glob, or vice versa.

## Decision

Filter resolution applies layers in this order, with later layers losing to earlier ones:

1. Source-level attributes (highest priority — closest to the symbol, most explicit author intent).
2. `signweave.yaml` rules.
3. Built-in defaults (lowest priority).

Every IR node carries a `FilterMetadata` field naming the source of the include/exclude decision (e.g., `Source = "[ClientExclude] on Foo.Bar"`) so that `signweave inspect --explain` can show why something landed where it did.

Note (state of 1.0.0-alpha.9): there is no `signweave inspect` command yet. `FilterMetadata` is recorded on the nodes that are generated; an excluded node is not recorded anywhere (#83).

## Consequences

- Easier: developers can override a config policy at the call site by sticking an attribute on the type, without editing config; the precedence is intuitive ("most local wins") and matches conventions in similar tools.
- Harder: extractors must apply the three layers in the right order and record the winning decision; debugging filter behaviour requires the `inspect` tooling.
- Risky: source-level overrides scattered throughout a large codebase can hide intent and make config-driven policies look broken when they're really being overridden one-off. Mitigated by `FilterMetadata` traceability, which makes every "why isn't X in the output" question answerable.
