# Diagnostics

SignWeave reports everything that makes a generated client less complete or less exact than the server as a **warning with a stable code** (ADR 0021). The client is still generated. The warning tells you what is missing or approximated, and why.

Codes are grouped by area: `SW1xxx` serialization detection, `SW2xxx` REST operations, `SW3xxx` hubs, `SW4xxx` types, `SW5xxx` configuration, `SW9xxx` project loading. A code keeps its meaning forever; retired codes are not reused.

Each warning has a **subject**: what it is about, without machine-specific paths. Examples are an operation (`Items.GetImage`), a hub method (`ChatHub.GetCount`), a type, a config key (`serialization.rest`) or a project file name (`Lib.csproj`). Code and subject together identify a warning in a [baseline](#warnings-baseline).

## Codes

| Code | Meaning | Typical cause and fix |
|---|---|---|
| `SW1001` | No JSON registration detected; property and enum naming fall back to `AsWritten`. | No `AddControllers`/`AddJsonOptions` (REST) or `AddSignalR`/`AddJsonProtocol` (SignalR) was found. Set `serialization.rest.*` / `serialization.signalR.*` in `signweave.yaml` to pin the policy. |
| `SW1002` | Controller actions that return `IResult` (`TypedResults.*`, `Results<…>`) write their responses with the HTTP JSON options (`ConfigureHttpJsonOptions`), and those lead to other property names or another enum format than `AddJsonOptions`, which the client is typed with. The message lists the affected operations (those with a response body). | Configure both from one helper: `AddJsonOptions(o => Configure(o.JsonSerializerOptions))` and `ConfigureHttpJsonOptions(o => Configure(o.SerializerOptions))` (ADR 0025). |
| `SW2001` | A `ProblemHttpResult` has a status that is only known at runtime, so it is not part of the generated result type. | Return a status-typed result (`NotFound<ProblemDetails>`), or declare the statuses with `[ProducesResponseType<ProblemDetails>(…)]`. |
| `SW2004` | One status declares different bodies. TypeScript types the body as their union; .NET falls back to `JsonElement`. | Use one body type per status, or accept the approximation. |
| `SW2005` | A member of a form DTO is an object or a collection of objects. A flat multipart form can't carry it, so it is left out of the form; the subject is the operation, the message names the member. | Send its values as separate form fields (scalars, files or collections of them), or accept JSON for that data. |
| `SW3001` | A non-streaming hub method declares a `CancellationToken`; the client omits it and the method is uncallable. | Remove the parameter and use `Context.ConnectionAborted`. |
| `SW4001` | Conflicting `[JsonExtensionData]` members (several on one type, or on a type and its base). | Keep exactly one extension-data member in the hierarchy. |
| `SW4002` | A referenced type is not generated, so the reference falls back to the any-type: TypeScript `unknown`, .NET `object` (System.Text.Json reads a `JsonElement` into it). The message names the referencing member, the missing type, and why it is missing. | A type outside the `include` set (widen the set or exclude the member), or a framework/package type that has no client counterpart (change the contract type). `JsonElement`/`JsonNode` are always the any-type and never warn. |
| `SW4003` | A custom enum converter derives from `JsonStringEnumConverter`, but its naming policy could not be read, so the member names are taken as written. At type level only a parameterless constructor calling `base(JsonNamingPolicy.X)` is understood; at property level a naming policy is not supported. | Use `JsonStringEnumConverter` with `[JsonStringEnumMemberName]`, or a converter subclass of the understood shape. |
| `SW5001` | Unknown key in `signweave.yaml`; it has no effect. The subject is the key path (`serialization.rest.enumNamng`, `targets[web].exclud`), and near misses get a "did you mean". | Fix the typo, or remove the key. Keys are case-sensitive camelCase. |
| `SW5002` | A known key that has no effect: `sourceProject` (the backend comes from `--project` / the `SignWeaveBackend` item) and `targets[].extends`. Both are removed in 1.0.0-beta.1. | Delete the key. |
| `SW5003` | A `Targets` string in `[ClientInclude]`, `[ClientExclude]` or `[ClientRename]` names neither a configured consumer (`targets[].name`) nor an adapter (`typescript`, `vue`, `react`, `dotnet`), so it matches nothing. Matching is case-sensitive; near misses get a "did you mean". The subject is the attributed type or member. | Fix the string, or add the consumer to `signweave.yaml`. |
| `SW9001` | The backend project could not be loaded completely. | Fix the build of the backend project; the extraction may be incomplete. |
| `SW9002` | A project-load warning, e.g. a project reference that hasn't been built. | Usually harmless; build the backend once, or accept it in a baseline. |

### Retired codes

| Code | Meaning | Retired in |
|---|---|---|
| `SW2002` | The operation returned a file and was left out of the client. | 1.0.0-alpha.4: file responses are binary arms (ADR 0026). |
| `SW2003` | The operation bound form data and was left out of the client. | 1.0.0-alpha.4: form-bound actions send `multipart/form-data` (ADR 0026). |

## Failing CI on warnings

The CLI prints each warning as `warning SW2002: Items.GetImage: …` and exits 0. Two flags make it strict:

```
signweave generate … --warnings-as-errors
signweave generate … --warnings-baseline signweave.warnings-baseline
```

- `--warnings-as-errors`: any warning fails the run (exit 1). Nothing is written.
- `--warnings-baseline <file>`: warnings listed in the file are accepted. Any other warning fails the run (exit 1, nothing is written). Entries that no longer occur are reported but don't fail; remove them, or rewrite the file.
- `--update-warnings-baseline` (together with `--warnings-baseline <file>`): writes the current warnings into the file instead of checking them, then generates as usual.

### Warnings baseline

A text file with one accepted warning per line, `CODE subject`. Blank lines and lines starting with `#` are ignored.

```
# Accepted warnings for this backend.
SW2002 Items.GetImage
SW9002 SignWeave.Attributes.csproj
```

## MSBuild (`SignWeave.Build`)

The MSBuild task logs the same warnings with their code, so MSBuild's own switches apply to them:

```xml
<PropertyGroup>
  <!-- Fail the build on these warnings. -->
  <MSBuildWarningsAsErrors>$(MSBuildWarningsAsErrors);SW2002;SW2004</MSBuildWarningsAsErrors>
  <!-- Downgrade accepted ones to messages. -->
  <MSBuildWarningsAsMessages>$(MSBuildWarningsAsMessages);SW9002</MSBuildWarningsAsMessages>
</PropertyGroup>
```

The warnings baseline file is a CLI feature.
