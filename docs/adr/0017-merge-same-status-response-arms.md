# ADR 0017: Merge response arms that share a status code

Date: 2026-09-26
Status: Accepted

Amends ADR 0013.

## Context

ADR 0013 turns every variant of a `Results<…>` return type into a response arm. A response arm is a status code plus the body that may come with it. `RestExtractor.BuildResponses` keeps only the **first** arm per status (`GroupBy(StatusCode).Select(g => g.First())`), because two .NET case records for the same status wouldn't compile. That loses information without any warning:

- `Results<Ok<A>, Ok<B>>` generates only `{ status: 200; body: A }`; `B` is gone.
- For `Results<NotFound, NotFound<ProblemDetails>>`, the result depends on argument order.

With derived arms (ADR 0018), the problem gets worse. A handler's 403 with a body and a derived, bodyless 403 are one status on the wire. Whichever arm wins, the client is wrong: it either reads a body that isn't there, or drops one that is.

`RestResponse` also can't represent this: it has a single `TypeRef? Type` and no notion of a body that is sometimes absent.

## Decision

1. **Merge instead of dropping.** The extractor merges all arms of one status into a single arm. Emitters stay unaware of the merge.
   - **Body types combine:**
     - all arms have the same type: `T`;
     - arms have different types: TypeScript gets the union `A | B`. .NET gets a `JsonElement`-backed body, plus a generator warning. .NET doesn't search for a common base type; the case is rare and usually unintended.
   - **Optional body:** if any merged arm has no body, the body becomes *optional*. In TypeScript that is `{ status: 403; body?: ProblemDetails }`; in .NET a nullable value on the single case record. Optional is not the same as nullable (ADR 0002): an optional body may be absent from the wire.
2. **IR:** `RestResponse` carries a list of body types, `BodyTypes` (empty means no body), and an explicit `IsBodyOptional` flag. `Type` stays only as a convenience view for the single-body case and returns `null` for several bodies; emitters read `BodyTypes`.
3. **Runtime:** an optional body is parsed only when the response body is non-empty. That check is the same in every target. The TypeScript `HttpAdapter` exposes no headers, so a content-type check isn't possible there, and the `HttpAdapter` contract stays unchanged. An empty 403 must not throw. (Note: since [ADR 0026](0026-binary-bodies.md) the response of an `HttpAdapter` has `headers`, and since [ADR 0027](0027-lenient-error-bodies.md) the JSON body of a declared error arm is read only where the content type is JSON or missing, and never throws.)
4. **Order:** arms are sorted with 2xx first and then by ascending status code. Type-argument order no longer matters, and merging leaves no meaningful "first".
5. **Diagnostics:** the generator warns when one status carries different non-empty bodies. This is legal, but usually a mistake.

## Consequences

- **IR change** on `RestResponse`; adapters must read the body list and the optional flag.
- **Breaking change** in generated output for operations that had several arms with the same status, or whose arm order changes.
- **No more silent loss:** previously dropped variants are now visible to the client.
- **Foundation for derived arms:** ADR 0018 adds them without further changes here.

## Later decisions

[ADR 0038](0038-response-body-forms.md) amends decisions 1 and 5. Where a client can tell the bodies of one arm apart, the arm says which one arrived (`kind` in TypeScript, one member per form in .NET), and there is no warning. Bodies a client cannot tell apart keep the union `A | B`, the `JsonElement` and the warning, `SW2004`. Three cases differ. An arm with a file among its bodies is read as the file, with `SW2004`. An arm with a body nobody declares among its bodies is `unknown` in TypeScript and `object?` in .NET, with `SW2004`. `ProblemDetails` next to a validation problem on an error status is `ProblemDetails` in .NET, with `SW2038` instead, unless `responses.problemDiscriminator` tells the two apart.
