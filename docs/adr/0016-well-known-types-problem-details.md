# ADR 0016: ProblemDetails as well-known types; records gain additional properties

Date: 2026-09-26
Status: Accepted

Amends ADR 0014.

## Context

`Microsoft.AspNetCore.Mvc.ProblemDetails` (RFC 9457) is ASP.NET Core's standard error body. Controllers typically return it through status-typed results such as `NotFound<ProblemDetails>`, `BadRequest<ProblemDetails>` or `Conflict<ProblemDetails>`. The ASP.NET team recommends these over `TypedResults.Problem(...)` when the status is fixed (dotnet/aspnetcore#65371). `ValidationProblem` carries an `HttpValidationProblemDetails` body. MVC's automatic `[ApiController]` 400 responses carry a `ValidationProblemDetails` body.

ADR 0014 keeps framework and NuGet types out of the type graph, so today a `ProblemDetails` body turns into a dangling reference. In TypeScript that is an import `schema.ts` doesn't export (TS2305); in .NET it is an unqualified name without a matching `using` (CS0246).

Three constraints shape the solution:

- **Extension members sit at the top level.** `ProblemDetails.Extensions` is `[JsonExtensionData]`, so `traceId` and friends sit next to `title`, not under an `extensions` key. The TypeScript client parses with `JSON.parse(body) as T` and has no mapping layer, so the TypeScript type has to describe that flat shape.
- **The generated .NET client must not depend on ASP.NET Core** (it targets `netstandard2.0` among others). No official `netstandard2.0` package provides a client-suitable `ProblemDetails`. NSwag, Kiota and Refit each ship their own.
- **The framework type's wire shape is not stable enough to copy at generation time.** Its JSON names are fixed lowercase only since ASP.NET Core 8.0.3; before that they followed the app's naming policy.

## Decision

1. **Well-known type catalog.** The extractor holds a small, hard-coded catalog and synthesizes ordinary `RecordType` definitions for:
   - `ProblemDetails`: `type`, `title`, `status`, `detail` and `instance`, all optional and nullable, with fixed wire names regardless of the detected naming policy;
   - `HttpValidationProblemDetails`: extends `ProblemDetails` and adds `errors: map<string, string[]>`. This field is required and non-null because the server always writes it. That is a deliberate deviation from Microsoft's OpenAPI output, which marks it optional; (Note: since #343 `errors` is optional where the server may leave it out: `errors?` in TypeScript, never `null`, and a nullable `Errors` in .NET. The main case is a backend that calls `AddProblemDetails()` after `AddControllers()`, or in an order that cannot be read: MVC writes a `TypedResults.ValidationProblem` of an action without `errors`, and warning `SW2029` reports it. The other cases are in the addenda of [ADR 0035](0035-model-validation-arm.md).)
   - `ValidationProblemDetails`: MVC's type, an empty subtype of `HttpValidationProblemDetails` so client names match the names in user code.

   A catalog type enters the model only when the API graph references it. It bypasses include/exclude with the traceable filter reason `WellKnown:<Name>`. It takes part in the output-name collision check (#54) like any other type, so a user type with the same emitted name is a fatal error; the fix is `[ClientRename]` on the user's type.
2. **Additional properties on records.** `RecordType` gains an optional "additional properties" attribute: a value type plus the name of the C# member that holds them.
   - TypeScript renders it as an index signature `[key: string]: unknown`.
   - .NET renders it as `[JsonExtensionData] public Dictionary<string, JsonElement>? Extensions { get; init; }`.
   - It is emitted only on the root record of a hierarchy, because System.Text.Json rejects extension data declared on both a type and its base.
3. **User subclasses** of the catalog types (e.g. `class OutOfStockProblem : ProblemDetails { … }`) are ordinary records whose `BaseType` points to the catalog definition.
4. **Result mapping.**
   - `ValidationProblem` maps to 400 with an `HttpValidationProblemDetails` body instead of no body.
   - `ProblemHttpResult` stays unmappable, because its status is only known at runtime. The extractor now reports a warning for it instead of dropping it silently; annotations are handled in #52.

### Rejected alternatives

- **A special `TypeRef` kind with hand-written templates per runtime.** No generator we surveyed treats ProblemDetails as a built-in. It rules out subclasses, which are the point of RFC 9457 extension members, and every renderer and import builder would need its own special case.
- **Walking the real framework symbol through the type-graph walker.** It couples the output to a symbol whose wire behaviour changed within .NET 8 servicing. The wire-relevant defaults ASP.NET adds, such as `traceId`, aren't visible in the symbol either.

## Consequences

- **IR change:** `RecordType` gets the additional-properties attribute. Adapters that ignore it keep compiling but emit a closed type.
- **Error bodies are typed** in every target, including targets with a non-empty include list.
- **Supported server versions:** backends on ASP.NET Core 8.0.0–8.0.2, whose ProblemDetails property names followed the naming policy, are out of scope.
- **Extension members are untyped** (`unknown` / `JsonElement`) unless a user subclass declares them.
- **Follow-up (#49):** user DTOs with `[JsonExtensionData]` can map onto the same concept.
