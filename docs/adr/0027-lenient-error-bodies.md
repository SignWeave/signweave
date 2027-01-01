# ADR 0027: Declared error arms read their body without throwing

Date: 2026-10-10
Status: Accepted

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
4. **2xx arms are unchanged.** Their body stays required and is parsed as before, so a 200 that carries something other than the declared JSON still throws. Single-response operations are unchanged as well: they throw on a non-2xx status (`ApiError` in TypeScript, `HttpRequestException` in .NET). *(Changed by [ADR 0040](0040-results-and-helpers-typescript.md), #292 and #297: every method returns a result, and none throws for a status. `ok()` in TypeScript throws the `ApiError`, `EnsureSuccess()` in .NET an `ApiException`, which is an `HttpRequestException`.)*
5. **Binary error arms are unchanged** (ADR 0026): they are read as files.

Vue and React inherit the change through the TypeScript client.

## Consequences

- **A declared error status always reaches the caller,** whoever answered. A check for 404 covers the backend's 404 and the proxy's; the body tells them apart.
- **Breaking in both families:** code that read the body of an error arm without a null check no longer compiles under `strictNullChecks` (`r.body.title`), or gets a nullable warning in C# (`notFound.Value.Title`). It has to handle the missing body.
- **The TypeScript adapter's `headers.get("Content-Type")` now matters.** An adapter that reports a wrong content type for a JSON error loses that body.
- **The raw text of a non-JSON error is not available** on a declared arm. A consumer that needs it reads it in the adapter or in a `DelegatingHandler`.
- **A declared non-JSON error body is still not modelled.** An arm annotated with, say, `text/plain` was parsed as JSON before and threw; it now has no body.

## Addendum: a success arm whose body is a `string` is read by the content type (#232)

Decision 4 says that a 2xx arm is parsed as JSON. For a `string` that is wrong half of the time (`TextResponsePremiseTests` asks a hosted backend):

- **MVC writes a `string` as `text/plain`,** the text as it is, for `string`, `Task<string>`, `ActionResult<string>` and `Ok("…")` behind `IActionResult`. The same action answers a JSON string when the request accepts `application/json` and nothing else, and always under `[Produces("application/json")]`. `fetch` sends `Accept: */*` and `HttpClient` none, so the generated clients get the text.
- **A typed result writes JSON:** `Ok<string>` and `Results<Ok<string>, …>`, whatever the request accepts.
- **`Content("…")`** has the content type the action gives it.

The extractor could predict the form from the return type and `[Produces]`, but a header a consumer adds to every request (`Accept: application/json`) changes it, and so does an output formatter the backend registers. We decided to read what arrives:

- **An arm whose only body type is a `string` is read by the response's content type.** JSON (`application/json`, a `+json` type) is parsed, and anything else is the response's text.
- **On a success arm (2xx) JSON has to parse and has to be a string,** as every success arm has to carry its declared body: an object, a number or `null` is refused (a `TypeError` in TypeScript, where `JSON.parse` alone would hand an object over as a `string`; a `JsonException` in .NET).
- **Without a content type nothing is parsed.** An adapter that returns no headers was first given the benefit of the doubt (text that is one JSON string was parsed), but then the text `"quoted"` lost its quotes, and no rule can tell the two apart. The adapter contract already says that `headers.get("Content-Type")` reports the response's type. The empty text is the empty string, so MVC's 204 for `null` and the empty 200 of `Ok<string?>` no longer throw.
- **The text is decoded with the charset the content type names.** `fetch`'s `text()` decodes UTF-8 whatever the response says, so `Content("…", "text/plain", Encoding.Latin1)` arrived garbled. Where the charset is not UTF-8, `responseText` of the runtime decodes the bytes of `blob()` with a `TextDecoder` for it, and falls back to `text()` where the platform has no `TextDecoder` or does not know the charset. .NET's `ReadAsStringAsync` does this itself.
- **An error arm with a `string` body is read the same way, and without throwing.** Decision 2 would drop `BadRequest("reason")`, which MVC answers as `text/plain`: everyday code whose body the caller wants. `tryReadString` (a private `TryReadString` in .NET) returns the text, or the JSON string, and no body when the response has none or says it is JSON and is no string. That amends "a declared non-JSON error body is still not modelled" for the one type that is text. A proxy's HTML for the same status then arrives as that string; the content type cannot tell it from the backend's text.
- **TypeScript:** `responseText`, `stringBody(response, text)` and `tryReadString` of the runtime. **.NET:** a private `ReadString` and `TryReadString` in each client class that needs them.
- **Not covered:** a status whose merged bodies include a `string` next to other types, which is parsed as JSON as before.

## Addendum: a success body that may be null (#246)

Decision 4 kept the body of a 2xx arm required. An action that returns `null` answers without that body, and both clients failed on it: a `SyntaxError`, a `JsonException`. Find-or-null endpoints are common. What the server writes (`NullResponsePremiseTests` asks a hosted backend, with MVC's no-content formatter as it is, with `TreatNullValueAsNoContent = false`, and removed):

| `null` returned as | Default | Without the no-content formatter |
|---|---|---|
| `T?`, `Task<T?>`, `ValueTask<T?>`, `ActionResult<T?>`, `Ok(null)` behind `IActionResult` | 204, no body, no content type | 200 `application/json`, `null` |
| `string?` in those forms | 204 | 200 `text/plain` with no body, the bytes of `""`; `null` as JSON when the request accepts JSON only |
| `Ok<T?>`, `Results<Ok<T?>, …>` | 200, no body, no content type | the same |

What the return type says about null changes nothing on the wire.

- **The IR says whether a body may be null:** `RestResponse.IsBodyNullable` (IR addition), next to `IsBodyOptional` and independent of it, as nullability and optionality are on a field.
  - **May be null:** a nullable value type, an annotated reference type, and a reference type without annotations. Code compiled without nullable annotations says nothing about null and returns it for "none" like any other; ADR 0033 treats its properties the same way. Typing them as never null would keep the failure this addendum removes.
  - **Read through** `Task<>`, `ValueTask<>`, `ActionResult<>` and the type argument of a typed result. Arms merged into one status (ADR 0017) are nullable when one of them is.
  - **Not from an annotation:** `typeof(Item)` carries no nullability. An untyped success annotation takes the declared body with its flag (ADR 0019, decision 2).
- **A nullable success arm is `T | null` (`T?` in .NET), and every form of "no value" is `null`:** a 204, an empty body and the JSON `null`. The clients do not ask which formatter the backend has.
  - **In a result with several arms** MVC's 204 has to reach the arm of the value: the 200 arm takes status 204 as well and reports its own status with `body: null`. Not where the operation declares a 204 arm.
- **A body that is not nullable has to be there.** A 204 or an empty body, and the JSON `null`, are errors that say what arrived, where the parser said `Unexpected end of JSON input`. TypeScript's `jsonBody` throws a `SyntaxError` for no body and a `TypeError` for `null`; .NET throws a `JsonException` and an `InvalidOperationException`. The JSON `null` used to pass in TypeScript, typed as the body.
- **A `string`:** an empty 200 is the empty string, nullable or not, since that is what `string F() => ""` writes as text. A 204, and an empty body without a content type (a typed result's null), are `null` for a nullable string; a 204 is an error for one that is not. Without the no-content formatter a null string is written with the bytes of an empty one, and arrives as `""`: the response does not say which it was.
- **Optional bodies are unchanged** (ADR 0017): absent is `undefined` in TypeScript. In .NET absent and null are both `null`.
