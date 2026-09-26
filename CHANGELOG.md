# Changelog

All notable changes to SignWeave will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

### Added
- All targets: `[ProducesResponseType]` (every form, including `<T>`) and `[ProducesErrorResponseType]` on actions, controllers and base classes are now read with MVC ApiExplorer semantics (ADR 0019).
  - For a status an annotation declares, it replaces the arm from `Results<…>`.
  - An untyped success status takes the declared return type; an untyped error status takes the error response type, which defaults to `ProblemDetails` under `[ApiController]`.
  - This types the statuses of a `ProblemHttpResult` and of untyped `IActionResult` endpoints. The `ProblemHttpResult` warning now only fires when no error annotation covers it. (#52)
- All targets: `ProblemDetails`, `HttpValidationProblemDetails` and `ValidationProblemDetails` are now well-known types (ADR 0016). They are emitted whenever the API references them (e.g. `NotFound<ProblemDetails>`), regardless of include/exclude. They have fixed RFC 9457 member names and top-level extension members: a TS index signature, and a .NET `[JsonExtensionData] Extensions`. User subclasses inherit from them. `ValidationProblem` now maps to 400 with an `HttpValidationProblemDetails` body instead of no body. `ProblemHttpResult` is still left out of the typed result, because its status is only known at runtime, but it now produces a generation warning instead of being dropped silently. Previously these bodies were dangling references that broke the generated clients. (#43)
- `serialization.rest.enumNaming` in `signweave.yaml` now actually forces string enum emission with the given naming policy for the REST surface, overriding both detection and the numeric-enum framework default. Previously documented (ADR 0009) but never consumed. (#37)
- `dotnet` target: new target options `rootNamespace` (root namespace and csproj/assembly name, default `<Backend>.Client`) and `clientName` (prefix for `<Name>Client`, `<Name>ClientOptions` and `Add<Name>Client()`, default the backend project name) in `signweave.yaml`. The MSBuild integration gains a matching `ClientName` item metadata; `RootNamespace`/`ClientName` metadata wins over the YAML options, and both are validated as C# names. (#42)

### Fixed
- `dotnet` target: a single-response operation whose body is a value type (e.g. `ActionResult<int>`, `Ok<bool>`, a `Guid` or an enum) no longer generates `DeserializeAsync<int>(…) ?? throw …`, which failed to compile (CS0019). Value types are now read as `T?`, which keeps the "server returned null body" check. (#99)
- `dotnet` target: `FacadeEmitter`/`OptionsEmitter`/`DiExtensionsEmitter` now sanitize the backend project name before using it as a C# type/method-name prefix, so a dotted project file name (e.g. `MyCompany.Core.csproj`) no longer produces invalid identifiers (`MyCompany.CoreClient`) and hundreds of compile errors on the generated client. (#36)
- All targets: a DTO member marked `[JsonExtensionData]` is now modelled as additional properties (ADR 0016) instead of an ordinary field. It becomes a TS index signature and a .NET `[JsonExtensionData]` dictionary, matching the wire, where its entries sit at the top level of the object. A member redeclared on top of a base that already has one (e.g. a `ProblemDetails` subclass), or several on one type, produce a warning, because System.Text.Json rejects both at runtime. (#49)
- All targets: a DTO that inherits from a plain (non-polymorphic) base class now keeps the inherited fields. TS-family interfaces include the base chain's fields, and the .NET client emits the base as a non-sealed record with the derived record forwarding its parameters (`: BaseDto(BaseId, BaseName)`). A base that is excluded for the target, or generic, is flattened into the derived type with its type arguments substituted. Previously every inherited field was silently dropped. (#92)
- `dotnet` target: DTO members with a server-side `[JsonPropertyName]` override now emit `[property: JsonPropertyName("…")]` on the generated record parameter. Previously the client's naming policy renamed them, so their values never deserialized (e.g. `user_id` expected as `userId`, silently left at its default). (#93)
- `dotnet` target: a polymorphic union variant whose base record declares its own primary-constructor parameters (e.g. `JobCommand(Guid JobId)` -> `PrintCommand(Guid JobId, string Message)`) now forwards those parameters through the base constructor call (`: JobCommand(JobId)`) instead of emitting an invalid parameterless base call (`CS1729`). TS-family targets (`schema.ts`, shared by React/Vue) now include the inherited field in the variant's interface instead of silently dropping it from the wire contract. (#40)
- `typescript`, `vue`, `react` and `dotnet` targets: a type-level `[ClientRename]` now reaches the generated code (declarations, references, union variants, base types and TS `import type` lists) instead of only the IR. Generation now fails when two emitted names would collide for a target, for example two types, controllers or hubs with the same simple name in different namespaces, or a type named like a generator-owned identifier such as `ApiError`. Previously these collisions went through silently as merged TS interfaces or duplicate C# declarations. The error lists every collision with the source types' full names and suggests `[ClientRename]`. (#54)

### Changed
- **BREAKING** — `typescript`, `vue`, `react` targets: the catch-all arm of a multi-status result is now `{ status: number; body: string; unexpected: true }`, and declared arms carry `unexpected?: false` (ADR 0020). The old catch-all's `status: number` overlapped every declared status, so `if (r.status === 200)` left `r.body` as `T | string`. After ruling out `r.unexpected`, `r.status` now narrows to the declared arm. (#98)
- **BREAKING** — all targets: REST operations now carry 401/403 arms derived from their authorization metadata (ADR 0018):
  - `[Authorize]` and `AuthorizeAttribute` subclasses on the action, controller or base classes add a bodyless 401.
  - A `Policy`, `Roles` or a custom subclass also adds a 403.
  - `[AllowAnonymous]` anywhere wins.
  - Derived arms merge with the handler's own arms of the same status.
  - An authenticated endpoint that returned a bare `T` becomes a status-discriminated result.
  - SignalR hubs are not covered (#46); fallback policies are not detected (#53). (#44)
- **BREAKING** — all targets: response arms that share a status code are now merged into one arm (ADR 0017) instead of keeping only the first.
  - `Results<Ok<A>, Ok<B>>` types the 200 body as `A | B` in TypeScript and as `JsonElement` in .NET, with a generation warning.
  - `Results<NotFound, NotFound<ProblemDetails>>` gives an optional body in either order: TS `body?: ProblemDetails`, .NET `NotFound(ProblemDetails? Value)`. It is parsed only when the response actually has one.
  - Arms are now ordered success first, then by ascending status code, rather than by type-argument order.
  - IR: `RestResponse` gains `BodyTypes`/`IsBodyOptional`. (#44)
- `signweave.yaml` target `options:` are now forwarded to the generators and validated when the config loads: unknown keys, non-string values, invalid names, and options on targets whose adapter takes none (`typescript`, `vue`, `react`) now fail generation instead of being silently ignored. (#42)
- All tooling, tests, and sample projects now target `net10.0` (migrated from `net8.0`).
- The generated `.NET` client csproj now multi-targets `netstandard2.0;net8.0;net10.0` (the `net8.0` leg is retained for consumers that have not yet moved to .NET 10).

## [1.0.0-alpha.1] - 2026-04-22

### Added
- `SignWeave.Attributes` — opt-in/opt-out attributes (`[ClientInclude]`, `[ClientExclude]`, `[ClientRename]`, `[HubReceiver]`, `[HubSendEvent]`).
- `SignWeave.Core` — intermediate representation (IR) for REST + SignalR models with orthogonal nullability/optionality, first-class polymorphism (`UnionType` + `DiscriminatorStrategy`), and per-target filter metadata.
- `SignWeave.Roslyn` — Roslyn-based extractor producing `Model` from an ASP.NET project, including `NullabilityAnalyzer`, `PolymorphismAnalyzer`, and `JsonOptionsDetector`.
- `SignWeave.Config` — `signweave.yaml` loader + filter precedence (Attribute > Config > Default, per ADR 0004).
- `SignWeave.Generators.TypeScript` — base TypeScript client: `schema.ts`, `rest-client.ts`, `hub-client.ts`, `runtime/http-adapter.ts`. Uses `@microsoft/signalr`.
- `SignWeave.Generators.Vue` — Vue 3 composables layered on the TS client (`composables/use<Resource>Client.ts`, `composables/use<Hub>Hub.ts`).
- `SignWeave.Generators.React` — React 18+ hooks layered on the TS client (`hooks/use<Resource>Client.ts`, `hooks/use<Hub>Hub.ts`).
- `SignWeave.Generators.DotNet` — multi-targeted `netstandard2.0` + `net8.0` C# client with `DateOnly`/`TimeOnly` polyfills for NS2.0.
- `SignWeave.Cli` — `dotnet tool install -g SignWeave.Cli` → `signweave generate` with `--target`, `--out`, `--config` flags.
- `SignWeave.Build` — MSBuild task package. Consumer csproj declares `<SignWeaveBackend>` items with `GeneratorTarget` + `OutputDir` metadata; the task runs before `CoreCompile` and writes client files idempotently.
- `samples/SampleBackend` — restaurant + order-tracking backend exercising polymorphism, camelCase enum naming, nullability edge cases, and SignalR server/receiver methods.
- Documentation: README with installation + quickstart pointers, end-to-end `docs/quickstart.md`, expanded `CONTRIBUTING.md`, `docs/pitfall-reference.md`, ADRs 0001–0011.
- Test suites across every library; end-to-end tests driving each adapter against `samples/SampleBackend`.
- GitHub Actions CI building and testing on ubuntu-latest + windows-latest with .NET 9.0.x.
- MIT license.
