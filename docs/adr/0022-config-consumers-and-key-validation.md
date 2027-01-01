# ADR 0022: Config targets are consumers of an adapter, and every key is checked

Date: 2026-10-01
Status: Accepted

## Context

`signweave.yaml` accepted keys it ignored, and its target names did two jobs at once.

- **Silently ignored keys (#48).** The loader skipped unknown keys, so a typo such as `enumNamng` changed nothing and said nothing. Several known keys were read but never used: `sourceProject`, and per target `adapter`, `output` and `extends`. The quickstart even documented a `rename:` key that never existed.
- **Name equals adapter (#122).** A target's `name` was also the generator id (`typescript`, `dotnet`, `vue`, `react`), so one config could hold only one block per adapter. Two Vue consumers with different surfaces (say a user app and an admin app) needed two config files. The `Targets` strings in `[ClientInclude/Exclude/Rename]` were matched case-sensitively against that id and never validated, so `"TypeScript"` or a consumer-style name silently had no effect.

## Decision

1. **Every key is checked against the config model.**
   - An unknown key is warning `SW5001`, naming the key path (`serialization.rest.enumNamng`, `targets[web].exclud`) and suggesting the nearest known key.
   - A known key without effect is `SW5002`: `sourceProject` and `targets[].extends`. Both are removed in 1.0.0-beta.1. (Note: they were not removed. Both are still read and ignored, with `SW5002`, which says to delete them, #264.)
   - The schema is read from the model types, so it can't drift.
   - These are warnings, not errors. "Strict" is `--warnings-as-errors`, a warnings baseline, or MSBuild's per-code switches (ADR 0021).
2. **A target is a consumer of an adapter.**
   - `name` is the consumer id. `adapter` is the generator and defaults to `name`, so existing configs keep working.
   - A name that isn't an adapter id needs an explicit `adapter`. `adapter` takes adapter ids only.
   - A consumer named after an adapter must use that adapter, so an adapter id in `Targets` means the same consumers either way.
   - `--target` and the MSBuild `GeneratorTarget` select a consumer and generate with its adapter. Without a config, or when the config has no consumer of that name, they name an adapter, as before.
3. **`output` is the consumer's default output folder,** relative to the config file. `--out` wins over it.
   - A run with `--config` and without `--target` generates every configured consumer into its own `output`, so each of them needs one. The project is loaded once, and the warnings of all consumers pass one gate before anything is written.
   - With a single consumer configured, `--out` still works and the old default `./generated` applies. With several, `--out` needs `--target`, and two consumers can't share an output.
   - The MSBuild `OutputDir` metadata defaults to empty: then `output` applies, else `$(MSBuildProjectDirectory)\generated` as before.
4. **`Targets` strings match consumers, and adapters as a family.**
   - A consumer name matches that consumer. An adapter id matches every consumer of that adapter, so `Targets = new[] { "vue" }` keeps meaning "all Vue consumers".
   - Matching stays case-sensitive.
   - A string that names neither a configured consumer nor an adapter is warning `SW5003`, with a "did you mean" for near misses.
5. **Out of scope for now:** a typed declaration of consumers in source (`[assembly: ClientTarget(...)]`) and config-level renames (`[ClientRename]` remains the way). (Note: since #85 a target has `renames`, for types and the clients of controllers and hubs; see [ADR 0004, addendum](0004-filter-precedence.md#addendum-renames-in-the-config-85).)

**Amendment (2026-11-24):** the `vue` and `react` adapters get their first target option, `restWrappers` (default `true`). With `false` the REST composables / REST hooks are not generated, the hub ones are; the files of an earlier run go the way of ADR 0024. It is checked like the `dotnet` options (#201).

## Consequences

- **One config can describe every consumer of a backend,** including several on the same adapter, and generate all of them in one run.
- **Typos and dead keys surface** as SW5001/SW5002/SW5003 warnings, which CI can make fatal.
- **Existing configs keep working.** A config that still has `sourceProject` or `extends` gets SW5002 until the key is deleted.
