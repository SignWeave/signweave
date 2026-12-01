# ADR 0038: An arm with several bodies says which one arrived

Date: 2026-12-01
Status: Accepted

Amends ADR 0017, ADR 0032 (addendum of 2026-11-30) and ADR 0035. Builds on ADR 0013 and ADR 0019.

## Context

A status can carry more than one body (#269): two results of the action for one status (`Results<Ok<A>, Ok<B>>`, ADR 0017), the action's own error next to the global one (ADR 0032, #261), the framework's `ProblemDetails` or `ValidationProblemDetails` next to either (ADR 0019, ADR 0035). Such an arm was an untagged union: `body?: ErrorInfo | ValidationProblemDetails` in TypeScript, `JsonElement?` in .NET. A caller had to guess from the structure which form arrived, and `SW2004` was raised wherever somebody had declared two bodies, whether or not they could be told apart.

## Decision

### 1. The generator decides, per arm, whether a client can tell the forms apart

At generation time, once every type is known, each arm with several body types is analysed (`BodyForms`). Evidence, strongest first:

1. **The JSON kind** (string, number, boolean, object, array): a form whose kinds no other form has. An enum is a string or a number as the surface's options write it, a dictionary an object, a collection an array. A string form also takes a body that is no JSON (`text/plain`), which is how MVC writes a `string` for most requests (#232).
2. **A member every form always writes, with values that differ:** an enum member, written by name or by number, whose values are disjoint between the forms. Not a `[Flags]` enum, whose combinations are no fixed set. Such a test is passed by most bodies of its form, not by all: an enum written as a number may have a value no member has (`default` is 0, and a cast puts any number there), and one written by name writes such a value as a number. A value in no form's set is therefore none of the forms: where a value test separates the forms, every one of them is tested by its values, and a member they all have is no test of the last one.
3. **A member one form always writes and the others do not have:** required in its response shape (ADR 0033), never null, no ignore condition (`[JsonIgnore(Condition = WhenWritingDefault)]` and the like make a member optional); every other form that is an object has to be **closed**: sealed (or a struct), without extension data, its own or a base's, and no dictionary. The server writes the **run-time type** of a body, whatever the declared type says (`RuntimeTypePremiseTests`): `ActionResult<T>`, `Ok(value)`, `TypedResults.Ok<T>`, `Results<Ok<T>, …>`, a plain `T` and `WriteAsJsonAsync<object>` all wrote the members of a derived class, a record's as well; only a member of another object, an element of a collection and `WriteAsJsonAsync<T>` were written as the declared type. So an instance of a type derived from one that is not sealed may have any member, and member absence is evidence only against a sealed type. Records are not sealed unless they say so.
4. **The content type `application/problem+json`**, for the `ProblemDetails` and `ValidationProblemDetails` the framework writes, where no other form is a `ProblemDetails`.

Member names are compared whatever their case, as System.Text.Json reads them on ASP.NET Core; a naming policy that was only guessed (`SW1001`) does not break a test.

### 2. What the framework writes as problem JSON (evidence 4)

`ProblemContentTypeTests` asks hosted backends, with no `Accept` header and with `*/*`:

| Who writes it | Content type |
|---|---|
| The automatic 400 of model validation, also through an `InvalidModelStateResponseFactory` that returns a `ValidationProblemDetails` in an object result | `application/problem+json` |
| MVC's `NotFound()` and the like under `[ApiController]` (client error mapping) | `application/problem+json` |
| `AddProblemDetails()` with status code pages, and with the exception handler (also with `CustomizeProblemDetails`) | `application/problem+json` |
| `Problem()`, `ValidationProblem()` of a controller; `TypedResults.Problem`, `TypedResults.ValidationProblem` | `application/problem+json` |
| An object result with a `ProblemDetails` or a subclass (`BadRequest(new ProblemDetails())`) | `application/problem+json` |
| A typed result with a `ProblemDetails` or a subclass (`TypedResults.BadRequest(problem)`) | `application/json` |
| A type of the backend's own (`NotFound(new ErrorInfo(…))`, `TypedResults.BadRequest(error)`, a middleware's `WriteAsJsonAsync`) | `application/json` |

So the content type tells the framework's problem from a type of the backend's own, and nothing else: a `ProblemDetails` of the backend's own may be written with it or without it. Evidence 4 is used only for a body the extractor knows the framework writes (the client error mapping, status code pages, an annotation without a type, the validation arm, `ValidationProblem`), and only where no other form is a `ProblemDetails` or derives from one.

**A limit:** the evidence assumes that only the framework's problem details carry that media type. A middleware that writes a type of the backend's own with it explicitly (`WriteAsJsonAsync(error, options: null, contentType: "application/problem+json")`) is not read (the global declaration names a type and a status, not how it is written), and such a body arrives as the `ProblemDetails` form. Declare such a type as a `ProblemDetails` (derive it from one), or write it as `application/json`.

### 3. The decision is total

The forms are ordered: the first form that a test separates from all the forms left, with the strongest evidence, comes first, and so on. The last form left is tested with a test of its own where it has one: a member it always writes, an enum member's values, the problem content type, or its JSON kind if it is no object; that test has to exclude the bodies of a form before it whose value test lets some of them through (evidence 2). A body that passes no test then fits none of the forms, and **arrives in the catch-all arm** (`{ status: number; body: string; json?: unknown; unexpected: true }`, `Unexpected` in .NET), although its status is declared: a proxy's answer is not forced into a form. Only an object without any such member is the **default form**: it is told apart only by not being the others, and takes every body no test takes. If two forms have no test that separates them, the arm is not distinguishable.

The decision is held in the IR: `RestResponse.Forms`, each a `BodyForm` with its type and its `BodyTest` (`JsonKindTest`, `MemberTest`, `MemberValuesTest`, `ProblemContentTypeTest`), null for the default form. An emitter follows it and decides nothing itself.

### 4. A distinguishable arm says which form arrived

- **TypeScript, Vue, React:** the arm is split by `kind`, the body's type as the client writes it (`"ErrorInfo"`, `"ProblemDetails"`, `"string"`, `"number[]"`); a rename follows the type's client name. Where the body may be absent (every error arm, ADR 0027; an optional success body) one more member has no kind:

  ```ts
  { status: 404; kind: "ProblemDetails"; body: ProblemDetails; unexpected?: false }
  | { status: 404; kind: "ErrorInfo"; body: ErrorInfo; unexpected?: false }
  | { status: 404; kind?: undefined; body?: undefined; unexpected?: false }
  ```

  Code that reads `r.body` without looking at `kind` still compiles: it sees the union.
- **.NET:** the case of the status has one nullable member per form, named after its type (`ErrorInfo`, `ProblemDetails`, `String`, `Int32`, `ItemList`), each deserialized with the client's options; the member of the form that arrived is set, none where the response has no body: `public sealed record NotFound(ProblemDetails? ProblemDetails = null, ErrorInfo? ErrorInfo = null) : OrdersGetResult;`. Pattern matching reads `case OrdersGetResult.NotFound { ErrorInfo: { } error }`. The alternative, a nested case per form (`NotFound.ErrorInfo`), was not chosen: it doubles the public types and breaks matching on the status alone.
- **Reading:** the body is read once. A text that is no JSON is the string form's; JSON is tested form by form. An error arm reads leniently (ADR 0027): no body, no JSON without a string form, the JSON `null` or JSON that does not deserialize is the arm without a body. A success arm throws for a missing body or `null`, as before.
- **Arms with one body are unchanged,** and so is every backend without an arm of several bodies.

### 5. What is not split, and SW2004

- **Not distinguishable:** the arm stays an untagged union (TypeScript) and `JsonElement?` (.NET), and `SW2004` says which forms cannot be told apart and what would make them distinguishable.
- **An arm with a file among its bodies, a success body that may be null, and a method that returns its body itself** (a single success arm with several bodies, ADR 0013) are not split either, and `SW2004` says why. A bare return has no place for a kind; turning it into a result would change the method's shape, which this decision leaves as it is.
- **`SW2004` is no longer raised for an arm whose forms a client tells apart,** whatever their origin: several results of the action, the action's own and the global body, the validation problem. It is raised once the model is known, no longer while arms are merged.

## Consequences

- **Breaking:** distinguishable arms change shape (`kind`, one member per form in .NET) and a declared status can arrive in the catch-all arm when its body is none of the forms. Code that read `JsonElement? Value` reads the member of the form; code that switched on the structure switches on `kind`.
- **Fewer warnings:** `SW2004` entries of a baseline whose arms are now distinguishable become stale; a stale entry is reported, not failed on.
- **Tested against hosted backends** in TypeScript and .NET: `string | ErrorInfo`, `ProblemDetails | ErrorInfo`, `ErrorInfo | ValidationProblemDetails`, three forms on one 400, a `ProblemDetails` of the action's own that is not distinguishable, an empty body, and a body that fits no form (`ErrorBodiesRoundTripTests`, `ModelValidationRoundTripTests`, `BodyFormRoundTripTests`).
- **Not covered:** a polymorphic union as a form is told apart only by its JSON kind; its discriminator is not used yet.
- **Sealed or not:** requiring a sealed type for member-absence evidence is the strictly sound rule. Two records of the backend that are not sealed, each with a member of its own, are therefore not told apart (`SW2004`, which says so); one of them sealed is enough. Counting "has its own always-written member" as a test of that form whatever the other form is, which would separate them and fail only for a derived instance carrying the other's member, is an open question.
