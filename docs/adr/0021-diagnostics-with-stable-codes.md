# ADR 0021: Diagnostics with stable codes, warnings as errors, and a warnings baseline

Date: 2026-10-01
Status: Accepted

## Context

SignWeave reports everything that makes a client less complete than the server as a warning. Before this ADR they were free-text strings: the CLI printed them and exited 0, and the MSBuild task logged them without a code. A CI step could therefore fail only on hard errors (#124). Warnings that mean a broken or incomplete client passed silently. Examples: a dropped file operation, a `ProblemHttpResult` with a runtime status, a skipped form-bound action, a type outside the include set.

Failing on *all* warnings is too blunt for a real backend: some warnings are known and accepted. Accepting some of them needs a stable way to name a warning.

## Decision

1. **Every diagnostic has a stable code.**
   - Format: `SW` plus four digits, grouped by area: `SW1xxx` serialization detection, `SW2xxx` REST operations, `SW3xxx` hubs, `SW4xxx` types, `SW5xxx` configuration, `SW9xxx` project loading.
   - All codes live in one catalog (`DiagnosticCatalog`, in `SignWeave.Core`, shared by CLI and MSBuild) and are documented in `docs/diagnostics.md`. A test checks that.
   - A code keeps its meaning; retired codes are not reused.
2. **Every diagnostic has a subject** that is stable across machines: an operation (`Items.GetImage`), a hub method, a type, a config key, or a project *file name*, never a path. `(code, subject)` identifies a warning.
3. **The extraction result carries structured diagnostics** (`ExtractionResult.Diagnostics`). `Warnings` stays as a `Subject: Message` view.
4. **CLI output:** `warning SW2006: Items.GetImage: …` on stderr; still exit 0 by default.
5. **`--warnings-as-errors`:** any warning fails the run with exit 1, and nothing is written.
6. **`--warnings-baseline <file>`:** one `CODE subject` per line, `#` comments.
   - Listed warnings are accepted. Any other warning fails the run (exit 1, nothing written), so the baseline is itself the strict mode.
   - Entries that no longer occur are reported but don't fail.
   - `--update-warnings-baseline` writes the current warnings into the file instead of checking them.
7. **MSBuild** logs every diagnostic with its code. MSBuild's own `MSBuildWarningsAsErrors` / `MSBuildWarningsAsMessages` then apply per code. The baseline file is a CLI feature for now.
8. **One strictness mechanism.** Configuration problems (unknown or ineffective `signweave.yaml` keys, unknown `Targets` strings) are warnings with `SW5xxx` codes, not a separate strict-config switch. "Strict" means `--warnings-as-errors` or a baseline.
9. **Unsupported shapes are left out, with a warning.** An operation the clients can't call correctly is omitted rather than generated wrong, and an `SW2xxx` warning names it. Examples were a file response (`SW2002`) and a form-bound action (`SW2003`); ADR 0026 generates both and retired the two codes. A hub method that returns a stream (`SW3002`) is a current example. A missing method is safer than one that returns 200 and silently does the wrong thing.
10. **Hanging type references compile.** A reference to a type that has no definition is reported (`SW4002`), naming the referencing member, the missing type and the filter decision behind it. Typical causes are a type outside the include set or a framework type. The reference falls back to the IR's any-type (TS `unknown`, .NET `object`, which System.Text.Json fills with a `JsonElement`) so the client still compiles. `JsonElement` and `System.Text.Json.Nodes` types *are* the any-type and never warn.

## Consequences

- **CI can fail on degraded clients** without failing on known, accepted warnings, and the accepted ones are listed in the repository next to the backend.
- **Breaking (CLI output):** warnings are printed as `warning SWxxxx: subject: message` instead of `warning: subject: message`. Scripts that parse the old prefix need updating.
- **Breaking (`SignWeave.Roslyn` API):** `ExtractionResult` is `(Model, IReadOnlyList<SignWeaveDiagnostic> Diagnostics)`; `Warnings` remains as a read-only view of strings.
- **New warnings need a code.** Adding a diagnostic means a catalog entry and a line in `docs/diagnostics.md`.

Note: ADR 0039 adds a severity to the codes. A few are an info, which is printed, never fails a run with `--warnings-as-errors` or a baseline, and needs no baseline entry; MSBuild logs it as a message.

## Addendum (2026-12-01): a REST action that streams is left out (#268)

Decision 9 holds for REST as it does for hubs (`SW3002`): an action whose signature or attributes show that it streams server-sent events (`ServerSentEventsResult<T>`, also in a `Task`, a `ValueTask` or a `Results<…>`; `text/event-stream` in `[Produces]` or `[ProducesResponseType]`) is left out of every client, with warning `SW2019`, which names the action and its URL. Generating it as a method that returns only a status was the alternative: it would never read the stream, and a later support for streams would have had to change that method's result. Leaving it out makes such support purely additive. As for a hub method, a type only the action uses is not generated, `inspect --explain` gives it as left out by the diagnostic, and a controller whose actions are all left out has no client. An action that only its code makes a stream is not seen and stays generated; the clients do not read an event stream where they have a choice.

### Addendum to the addendum (2026-12-02): a streaming action keeps its URL (#272)

Every operation of the TypeScript family now has `url` on its member, which gives the URL a call would request. A streaming action gets such a member too, with `url` only. It is not callable, because the client still cannot read the stream. The rule has no exception: every operation has a member with `url`, and the member is callable when the client can call the operation. When streams are supported later, making the member callable only adds something, as the original addendum wanted.

- **IR:** a streaming operation stays in the model, with `RestOperation.IsStreaming` set. It carries only what forms its URL: its path and query parameters. It has no body, form, header or cookie parameter, no response and no authorization. So a type that only those use is still not generated, and no response warning is reported for it. `Responses` is empty.
- **Targets:** every consumer of the operations handles the flag. The TypeScript family emits the `url` member and no `HttpOperation` constant, since the member is never sent. The .NET generator drops streaming operations, and a controller left without operations, before it emits anything, so its output stays byte-identical. The .NET name-collision check ignores them. `inspect --explain` shows the action as generated with its URL only for a TypeScript target, and as left out by `SW2019` for a .NET target.
- **`SW2019`** stays a warning. Its text says, per target, that the client has the URL but cannot call it (TypeScript family), or that the operation is left out (.NET). It still names the URL and how to read the stream.
- **Known gap:** the type registry is shared by all targets. A type that only a streaming operation's route or query names (an enum in its query, for example) is now emitted by the .NET target too, although no .NET member uses it.

## Addendum (2026-12-01): a backend that cannot be read fails with exit code 3 (#260)

A backend that cannot be loaded or compiled well enough to trust a client of it fails the run with an error of the `SW9xxx` family (`SW9001`, `SW9003` to `SW9006`). Such an error is no warning: neither `--warnings-as-errors` nor a baseline applies to it, and it fails `generate`, `generate --check` and `inspect` before anything is extracted, compared or written.

It has an exit code of its own, so that a pipeline can tell "the backend is broken" from "regenerate and commit":

| Exit code | Meaning |
|---|---|
| `0` | The run succeeded; under `--check`, the output is up to date. |
| `1` | The run failed: a rejected warning, a difference under `--check`, a configuration error, a name collision, a `--project` or `--config` file that does not exist. |
| `2` | The command line cannot be read; the usage is printed. |
| `3` | The backend cannot be read (`SW9xxx` errors). |

The MSBuild task is not affected: it logs each error as a build error with its code.