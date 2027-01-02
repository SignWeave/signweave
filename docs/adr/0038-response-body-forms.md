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

## Addendum (2026-12-01): several success forms make a result (#269)

Section 5 left a method that returns its body itself as it was: an action whose only arm is a success with several bodies (`Results<Ok<Shelf>, Ok<Crate>>` on an anonymous action without validation or global arms) returned `Promise<Shelf | Crate>` and `Task<JsonElement>`, and `SW2004` was raised whether or not the bodies could be told apart. A success body that may be null was not split either. Both left a caller to guess where the generator knows.

**Decision, one rule without exception: a method returns its body itself only when the operation has exactly one success form and no other arm, where a file form counts as the form of its arm.** One arm, of a status below 400, with at most one body or with a file among its bodies (an arm with a file is read as a file whatever else it declares, before this addendum and after it, so a file next to a JSON body stays `Promise<FileResponse>` and `Task<FileResponse>`) (`RestResults.IsResult` in the IR, which the extractor and every emitter ask). Everything else is a result, the union of the arms and the catch-all arm, as ADR 0013 describes:

- **Several forms on one success status** (`Results<Ok<Shelf>, Ok<Crate>>`) are an arm of a result. Its forms carry `kind` under the rules of this ADR: told apart, the arm is split and nothing is reported; not told apart, it is an untagged union (`JsonElement` in .NET) and `SW2004` names the forms and the reason. `SW2004` is no longer raised because a method returned its body itself.
- **A typed body next to one nobody declares** (an interface, a type of a package, read as `object`) is read by its content type (#267): the arm is `{ status: 200; body?: unknown }` and `Ok(object? Value)`, as an arm whose body nobody declares; the union with `unknown` is `unknown`, and `SW2004` says that the typed form is not told apart. Before, the type said `body: Shelf | unknown` while the reader returned no body for an empty response, which did not compile.
- **Several success statuses** (200 with `Shelf`, 201 with `Crate`) were already a result, as every operation with several arms; each status is an arm of its own.
- **A success arm whose bodies may be null** is split like any other. The JSON `null`, an empty body and the 204 MVC answers for a null value are no form: their JSON kind is one no splittable form has (a form whose kinds include null, `object`, makes the arm indistinguishable anyway). They arrive as the arm without a kind: `{ status: 200; kind?: undefined; body: null; unexpected?: false }` in TypeScript, the case with every member null in .NET (`Ok(Shelf? Shelf = null, Crate? Crate = null)`), as an absent body does for an error arm. The null is not given a kind of its own (`kind: "null"`): no kind names a body that is no form, and a caller tests `body === null` as for an arm with one body.

**Consequences:** breaking for the methods concerned, whose return type changes from the body to a result; the type of a method with exactly one success form is unchanged, and so is the output of both sample backends. Vue and React follow through the types of the TypeScript client.

## Addendum (2026-12-01): a type without a derived type in the source counts as closed (#269)

Evidence 3 counted member absence only against a sealed type or a struct, because the server writes the run-time type of a body (`Ok<Crate>(new CratePlus { Label = … })` writes `label`). Records are not sealed unless they say so, so two ordinary records of a backend were `SW2004`, and the way out was to make the backend add `sealed`, which the generator should not require. The open question of the Consequences is answered by the source instead.

**Decision:** a class or record that is not sealed also counts as closed when **no type of the source the generator reads derives from it**: the backend's project and the referenced projects whose source is at hand, the set the type graph walks. `DerivedTypes` walks every type of that source once per run and notes each of its base types, direct or indirect (a generic type's definition for a class deriving from one of its instantiations, a record for a record deriving from it, nested types included). What stays **open**:

- a type with a derived type anywhere in that source;
- a type declared only in metadata (a package, a prebuilt assembly), whose derived types cannot be excluded, unless it is sealed or a struct;
- an abstract type and an interface: what arrives is an instance of something else;
- a type with extension data, its own or a base's, and a dictionary, as before; `object`; a type parameter.

Where forms stay indistinguishable because one of them has a derived type, `SW2004` names it: "Crate has the derived type CratePlus, which may carry any member" (likewise for an abstract type, an interface and a type of a compiled assembly).

**The limit:** a type deriving from a public type of the backend in an assembly whose source is not read (a plug-in, a package built on the backend's contracts) is not seen. Such an instance carries its base's members and maybe another form's distinguishing member; the forms are tested in their order, so it arrives under the kind of the first form whose test it passes, which may be the other form's. `sealed` on the type rules it out.

**Consequences:** breaking for backends with such arms: they are split by `kind` where they were an untagged union, and their `SW2004` entries become stale. A form with a derived type in the source is still told apart from a closed one by a member of its own, which every derived instance carries too.

## Addendum (2026-12-02): the rule of the TypeScript family is one result for all (#292)

The rule of the first addendum ("a method returns its body itself only when the operation has exactly one success form and no other arm") now holds for the .NET client only. Since #297 it holds for no client: the .NET client returns a result for every method too ([ADR 0040, addendum](0040-results-and-helpers-typescript.md#addendum-2026-12-04-the-net-client-returns-a-result-too-297)). In TypeScript, Vue and React every method returns a result; `ok()` gives the body of such a method ([ADR 0040](0040-results-and-helpers-typescript.md)). The arms of section 4 are the runtime's `ApiResponseWithKind` and `ApiResponseWithoutKind`, and the null of the first addendum `ApiResponseNullWithoutKind`.

## Addendum (2026-12-08): the framework's plain problem and a validation problem (#358)

An arm whose bodies are exactly the framework's `ProblemDetails` and one validation problem (`HttpValidationProblemDetails` or `ValidationProblemDetails`), for an error status, is never told apart by the evidence of section 1: both are written as `application/problem+json`, so evidence 4 separates nothing, and `ProblemDetails` has extension data, so the `errors` of evidence 3 is no evidence. Until now such an arm was a union with `SW2004`, and its `JsonElement` in .NET. Since ADR 0035's addendum of 2026-12-08 it is the arm of every operation whose 400 is declared as `ProblemDetails` next to model validation, so `SW2004` would be reported for most operations of such a backend, without a change of its types that could end it.

**Decision:** the pair is decided before the evidence, by one rule:

- **Without a declaration** the arm is not split and `SW2004` is not reported for it. TypeScript types the body as the union of the two. .NET reads it as `ProblemDetails`, the base of both, instead of a `JsonElement`: the validation problem's `errors` are in `Extensions["errors"]`. This is an emitter rule of the .NET adapter (an arm without forms whose two bodies are the pair), not an IR change; the IR keeps the two bodies. One warning per target, not per operation, `SW2038` (subject `responses.problemDiscriminator`), counts the operations and names the first five; targets that have the same operations share one line, and one baseline entry accepts all.
- **`responses.problemDiscriminator`** in `signweave.yaml` declares a member the backend writes into both (`property`) with its value in the plain problem (`problem`) and its values in a validation problem (`validation`). The arm is then split into two forms with a values test on that member (the member's name compared whatever its case, the values exactly), the validation problem first, as any arm of section 4: `kind` in TypeScript, one member per form in .NET. A body that passes neither test, also one without the member, is no form and arrives in the catch-all arm (section 4). Nothing warns.
- **The key acts on the pair only.** An arm with a third body (a type of the backend's own next to both), with both validation problems, or with one of the two alone is decided by the evidence as before, with or without the key; a backend without the pair generates the same with the key as without it.
- **`errors` keeps its requiredness** from the rules that set it (ADR 0035, addenda for #343, #345 and #351; #352); the split changes no member.

**Not covered:** a discriminator of `[JsonPolymorphic]` on a type of the backend as general evidence. It cannot be put on the framework's types, polymorphism options for `ProblemDetails` are not applied to model validation's answer, and for the backend's own types it is a question of its own, for a separate issue.

**Consequences:** breaking: arms that were `ProblemDetails` alone because ADR 0035 kept them as declared are the union in TypeScript; arms of the pair that were `JsonElement?` in .NET are `ProblemDetails?`; their `SW2004` baseline entries become stale; `SW2038` is new. The contract modifier the responses reference shows is reported as `SW1004`, once per JSON options, since modifiers are not read.

## Addendum (2027-01-02): a member without nullable annotations is evidence (#354)

Since #354 a reference without nullable annotations may be null in the model ([ADR 0002](0002-nullability-optionality-orthogonal.md)). It still counts for the third evidence, as it did when the model took it for never null: the test looks for the key, which the server writes for a null as well, unless an ignore condition leaves it out. Without this, every backend without annotations would have lost the kinds of its responses. A member that its code marks as nullable is no evidence, as before.
