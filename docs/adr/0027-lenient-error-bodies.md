# ADR 0027: Declared error arms read their body without throwing

Date: 2026-10-10
Status: Proposed

Amends ADR 0013 and ADR 0017.

## Context

ADR 0013 gives every declared status of a multi-status operation its own arm, and the generated clients parsed the body of each arm as JSON: TypeScript with `JSON.parse`, .NET with `JsonSerializer.Deserialize`. That holds as long as the backend itself answers. A reverse proxy, a CDN or a gateway in front of it answers the same status differently: Traefik sends `404 page not found` as plain text, a CDN sends an HTML page, and an unrouted path sends nothing.

For such a response the parser threw before the caller saw the status: a `SyntaxError` in TypeScript (#151), a `JsonException` in .NET (#154). The 404 then looked like a network error: a consumer could not tell "this resource is not deployed yet" from "the request failed", and a retry policy retried it.

ADR 0017 already made a body optional when an arm without a body was merged into the status, but it only checked for an empty body, because the TypeScript `HttpAdapter` exposed no headers then. Since ADR 0026 the response has `headers.get(name)`.

We considered three shapes:
- **Optional body on the error arm.** The arm keeps its status, and the body is there only when the response carries the declared JSON.
- **Route the response to the catch-all arm** (`unexpected: true` in TypeScript, `Unexpected` in .NET; ADR 0020) and keep the raw text. No type changes, but a declared 404 would arrive in two arms, and the consumer's 404 branch would miss the proxy's 404.
- **Optional body on every arm,** 2xx included. Every caller of a multi-status operation would have to handle a missing success body, for a case that is a broken deployment rather than an expected answer.

## Decision

1. **A declared arm with a status outside 2xx has an optional body.** This holds whether or not the IR marks the body optional, and for merged bodies.
   - TypeScript: `{ status: 404; body?: ProblemDetails }`, and `body?: A | B` for merged bodies.
   - .NET: a nullable value on the case record, `NotFound(ProblemDetails? Value)`. A value-type body becomes `int?`, and merged bodies `JsonElement?`.
2. **The client reads that body with a helper that never throws:** `tryReadJson` in the TypeScript runtime, a private `TryReadJson<T>` in each .NET client class that needs one. It returns no body (`undefined`, so the arm has no `body` member; `null` in .NET) when:
   - the content type is present and is not JSON (`application/json` or a `+json` type such as `application/problem+json`);
   - the body is empty;
   - the body does not parse as JSON.
3. **A response without a content type is parsed if it can be.** A TypeScript adapter that wraps another HTTP library and returns no headers keeps its error bodies.
4. **2xx arms are unchanged.** Their body stays required and is parsed as before, so a 200 that carries something other than the declared JSON still throws. Single-response operations are unchanged as well: they throw on a non-2xx status (`ApiError` in TypeScript, `HttpRequestException` in .NET).
5. **Binary error arms are unchanged** (ADR 0026): they are read as files.

Vue and React inherit the change through the TypeScript client.

## Consequences

- **A declared error status always reaches the caller,** whoever answered. A check for 404 covers the backend's 404 and the proxy's; the body tells them apart.
- **Breaking in both families:** code that read the body of an error arm without a null check no longer compiles under `strictNullChecks` (`r.body.title`), or gets a nullable warning in C# (`notFound.Value.Title`). It has to handle the missing body.
- **The TypeScript adapter's `headers.get("Content-Type")` now matters.** An adapter that reports a wrong content type for a JSON error loses that body.
- **The raw text of a non-JSON error is not available** on a declared arm. A consumer that needs it reads it in the adapter or in a `DelegatingHandler`.
- **A declared non-JSON error body is still not modelled.** An arm annotated with, say, `text/plain` was parsed as JSON before and threw; it now has no body.
