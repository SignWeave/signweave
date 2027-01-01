# ADR 0020: The TypeScript catch-all arm carries an `unexpected` flag

Date: 2026-09-26
Status: Accepted

Amends ADR 0013.

## Context

ADR 0013 ends every TypeScript multi-status result with a catch-all arm `{ status: number; body: string }` for statuses the operation doesn't declare. Its `status: number` overlaps every declared arm. So TypeScript can't narrow on the status: after `if (r.status === 200)`, `r.body` is `T | string`, and consumers need a cast or an unrelated guard to read a typed body (#98).

We checked the alternatives with `tsc --strict`:
- **A branded status** (`number & { __brand }`): `status` stops being a discriminant altogether, so nothing narrows.
- **A literal discriminant on every arm** (e.g. `kind`): works, but changes every arm's shape.

## Decision

- The catch-all arm becomes `{ status: number; body: string; unexpected: true }`.
- Every declared arm gains an optional `unexpected?: false`.
- The generated `switch` returns `unexpected: true` from its `default` branch.
- After `if (!r.unexpected)` (or `r.unexpected || …`), `r.status` discriminates the declared arms in both `if` and `switch`.

Vue and React inherit the change through the TypeScript client.

## Consequences

- **Typed bodies without casts:** consumers read typed bodies after ruling out the catch-all.
- **Breaking for the TypeScript family:** the declared arm objects gain an optional member, and code that built catch-all values by hand must add `unexpected: true`. Status checks written the old way keep compiling, but only the new pattern narrows.
- **.NET unaffected:** its sealed-record union already narrows by type.

## Amendment (#195): the catch-all arm has the JSON of a JSON response

ADR 0027 made the declared error arms lenient about bodies that are not JSON. The catch-all arm was the opposite case: it handed every body over as text, also when the server had sent `application/json`, typically an error object written by a middleware. The caller had to parse it again and could not tell from the arm whether that was worth trying.

We considered changing `body` to the parsed value (`body: unknown`). That breaks every caller that reads the text today, and it loses the text of a response that is not JSON.

- **The shape stays compatible.** `body: string` remains the response's text, whatever it is.
- **The arm gains `json?: unknown`.** It is set when the response's content type is JSON (`application/json` or a `+json` type) and the text parses, and absent otherwise.
  - A response without a content type is not tried, unlike a declared error arm (ADR 0027): there the operation declares that the status carries JSON, here nothing does, and text that happens to parse (`502`) is not a value.
  - JSON `null` is a value: the member is there and is `null`.
- **TypeScript:** the generated `default` branch calls `readUnexpected(response)` from the runtime, which reads the text once and never throws.
- **.NET:** the catch-all case keeps its positional members and gains a member next to them: `Unexpected(int Status, string Body) { JsonElement? Json { get; init; } }`. Its constructor and its deconstruction are unchanged, so code that builds or takes apart the case keeps compiling, also for netstandard2.0. Each client class with a result type has a private `ReadUnexpectedJson`. The case stays equal by status and body text alone: `Json` is that text parsed and a `JsonElement` has no value equality, so as part of the record's equality it would make two received values unequal and `new R.Unexpected(500, body) == received` false. The case therefore declares its own `Equals` and `GetHashCode`.
- **Not typed.** The value is `unknown` / `JsonElement`. A body that should be typed is declared: per action, or once for the whole API.
- **Single-response operations are unchanged:** `ApiError.body` and `HttpRequestException` are as before.

## Addendum (2026-12-02): the catch-all arm has a name (#292)

The catch-all arm is the runtime's object type `UnexpectedResponse`, with the members above, and every declared arm is one of the runtime's `ApiResponse…` types, with `unexpected?: false`. `ApiError.body` is gone: `ApiError.response` is the arm that arrived ([ADR 0040](0040-results-and-helpers-typescript.md)).

In .NET every REST method returns its result record since #297, so operations with one response have the `Unexpected` case too. `EnsureSuccess()` throws an `ApiException`, which is an `HttpRequestException` (ADR 0040, addendum of 2026-12-04).
