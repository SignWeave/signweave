# ADR 0007: Frontend-framework adapters compose on top of the TypeScript adapter

Date: 2026-04-18
Status: Accepted

## Context

SignWeave's v1 frontend targets — TypeScript (base), Vue 3 composables, React 18+ hooks — share the same underlying type definitions and the same low-level REST and SignalR client primitives. Only the framework-specific wrappers differ: Vue emits composables built on `ref`/`onScopeDispose`, React emits hooks built on `useEffect`/`useMemo`. Post-v1 targets (Angular, possibly React Native) follow the same pattern.

Two approaches: (a) each adapter emits a fully standalone client and its own copy of the shared types; (b) framework adapters declare a base adapter and emit only their own additions on top of the base's output.

## Decision

A shared `ExtendsAdapter` mechanism lets a framework adapter declare a base (`typescript`) and contribute only its own files. The Vue and React adapters consume the TS-adapter output and emit composables/hooks alongside it; they do not redefine the underlying types or low-level clients.

Note (state of 1.0.0-alpha.9): the composition is built into the generators. The Vue and React generators call the TypeScript generator and add their files to its output; there is no `ExtendsAdapter` mechanism an adapter declares, and the `targets[].extends` key of `signweave.yaml` has no effect (warning `SW5002`).

## Consequences

- Easier: shared types and low-level clients live in one place — bug fixes propagate without per-framework edits; consumers of multiple frameworks share one set of types; adapter authors can stay focused on the framework idioms.
- Harder: the adapter-composition contract must be stable and well-defined; the base adapter cannot freely change its public emission shape (file names, exported symbols) without breaking dependent adapters.
- Risky: deep extension chains (TS → React → React-Native?) become hard to reason about. Mitigated by limiting v1 to single-level composition (framework adapters extend `typescript` only, not each other). Multi-level composition can be added in a follow-up ADR if a real use case emerges.
