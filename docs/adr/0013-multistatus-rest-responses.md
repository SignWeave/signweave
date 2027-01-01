# ADR 0013: Multi-status REST responses as discriminated results

Date: 2026-06-29
Status: Accepted

## Context

`RestExtractor.BuildResponses` emits exactly one `RestResponse` per operation, and both generators read only `Responses[0]`, returning the bare success type (`Promise<T>` / `Task<T>`). This loses every non-success outcome.

Modern ASP.NET controllers express the full outcome set in the return type via `Microsoft.AspNetCore.Http.HttpResults` — e.g. `Task<Results<Ok<T>, NotFound, BadRequest<string>>>`. A backend that uses this pattern on every endpoint expects the generated client to discriminate all statuses, not just the happy path. `RestOperation.Responses` is already a list, so the IR can represent this without a shape change; the decision concerns the **generated-output shape** (an adapter-output change, which requires an ADR).

## Decision

Extract **all** variants of a `Results<…>` (and bare `HttpResults`) return type into `RestOperation.Responses` (2xx first), via a fixed `HttpResults`→(status, body?) mapping. Generators emit a **discriminated result** when an operation has ≥ 2 response statuses; single-response operations keep the bare-`T`/`void` return (backward compatible).

- **TypeScript** (inherited by Vue/React): a status-discriminated union `{ status: N; body: T } | … | { status: number; body: string }` (the last is a catch-all for unmodelled statuses). The generated method switches on `response.status`; adapters stop throwing on non-2xx (transport errors still throw).
- **.NET**: a per-operation sealed-record union (`abstract record XxxResult` with one nominal case per status + an `Unexpected(int Status, string Body)` catch-all), matched via C# 9 `switch` expressions. The method switches on `(int)response.StatusCode`; `EnsureSuccessStatusCode()` is removed.

Rejected alternatives: a generic `OneOf<…>` type (structural arity limit, undiscoverable `AsT0` call sites, runtime dependency); exception-based errors à la Kiota (discards the typed variants, contrary to the goal).

## Consequences

- Clients can exhaustively handle every documented response, type-safely, idiomatically per target.
- **Breaking change** to generated REST output for multi-status operations (return type changes). Acceptable at alpha; surfaced via `feat!:`.
- Generator method bodies and the sample/runtime adapters change (non-2xx no longer throws). Sample runtimes must be updated.
- No IR structural change; `Responses` already modelled this. The mapping table must be maintained as new `HttpResults` types appear.

## Later decisions

The shape decided here was refined by later records; where they differ, they hold:

- Arms of one status are merged instead of the first one winning (ADR 0017).
- An operation with one handler arm becomes a discriminated result too when another arm is added to it: a 401 or 403 derived from authorization metadata (ADR 0018), or a global arm (ADR 0032).
- The TypeScript catch-all arm is `{ status: number; body: string; json?: unknown; unexpected: true }`, and the declared arms have `unexpected?: false`, so that `status` narrows (ADR 0020). The .NET `Unexpected` case has a `Json` property as well.
- The body of a declared error arm is optional and read without throwing (ADR 0027).
- Response annotations (`[ProducesResponseType]`) are a second source of arms (ADR 0019).

## Amendment (#213): an action without a result answers 200

A controller action that returns `void`, `Task` or `ValueTask` was given a `204` arm. MVC answers such an action with **200** and an empty body, with and without `[ApiController]` (`VoidActionStatusTests` asks a real pipeline); 204 is what `NoContent()` answers. With one arm nobody saw it, because the method returns nothing and accepts any success. Next to a second arm (a derived 401, a global arm) the real answer matched no arm and arrived in the catch-all arm. The arm is now `200` without a body.

## Amendment (#241): an operation that only answers an error status returns a result

An operation whose only arm is an error status (`NotFoundResult Gone() => NotFound()`, a placeholder, a deliberate 410) had one arm, so its method returned the bare body and threw for a status that is not 2xx: it threw on every call (`MvcResultClassesTests` and its TypeScript counterpart ask a hosted backend). Such an operation now returns the status-discriminated result, with its arm and the catch-all arm (`Promise<{ status: 404; body?: ProblemDetails; … } | { …; unexpected: true }>`, `Task<ItemsGoneResult>`), so the answer it is declared to give is received. An operation whose only arm is a success, an informational or a redirect status keeps the bare value. The IR is unchanged; each generator decides it in one place (`HasStatusResult`).

The arm of a result class with an error status and a value (`BadRequestObjectResult`, `NotFoundObjectResult`, `ConflictObjectResult`, …) had no body, so the value the server writes was lost there, and with this change also for an operation that has only that arm, whose thrown `ApiError` had carried it as text. Such an arm now has an untyped body (`PrimitiveKind.Object`, no new IR): TypeScript reads it as the catch-all arm does, the JSON where the response is JSON and otherwise the text (`body?: unknown`); .NET the same into `object? Value` (a `JsonElement` or the text). (Note: since #267 such a body is read by its content type, like every untyped body: a body that is neither JSON nor text is a `FileResponse`, and JSON that does not parse is no body; see [ADR 0019](0019-response-annotations.md), addendum of 2026-12-01 for #267, point 4.) `SW2006` still reports that the type is unknown.

## Addendum (2026-12-02): every TypeScript method returns a result (#292)

In the TypeScript family a method no longer returns its body for one response: every method returns a result, and none throws for a status. The arms are named by object types of the runtime, and `ok()` and `expectStatus()` take a result apart ([ADR 0040](0040-results-and-helpers-typescript.md)). The .NET client is unchanged by it (#297). (Note: since #297 the .NET client follows: every REST method returns its result record, also for one declared response. `EnsureSuccess()` gives the success body or throws an `ApiException`; a result without a success arm, with success arms of different bodies, or with a success arm of several forms that a client tells apart ([ADR 0038](0038-response-body-forms.md)) has none. See ADR 0040, addendum of 2026-12-04. So the bare value that the amendment for #241 above still names is gone from every client.)
