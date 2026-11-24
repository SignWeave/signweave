# ADR 0025: Controllers' two JSON option sets are compared, not modelled

Date: 2026-10-01
Status: Accepted

## Context

An ASP.NET Core controller serializes JSON with two independent option sets (#138):

| What | Options |
|---|---|
| Request bodies (`[FromBody]`), always | MVC `JsonOptions`, set with `AddControllers().AddJsonOptions(…)` |
| Responses of `ActionResult<T>`, `T`, `ControllerBase.Ok(x)` | the same MVC options (they become an `ObjectResult`) |
| Responses of actions that return `IResult` (`TypedResults.*`, `Results<…>`, `Ok<T>`, …) | `Microsoft.AspNetCore.Http.Json.JsonOptions`, set with `ConfigureHttpJsonOptions(…)` or `Configure<…>` |

MVC wraps a returned `IResult` in an action result that only calls `IResult.ExecuteAsync`, and `Ok<T>` writes through `HttpResultsHelper.WriteResultAsJsonAsync`, which resolves the HTTP options from DI. The ASP.NET Core team treats this as intended: dotnet/aspnetcore#61202 was answered with "use `ConfigureHttpJsonOptions`", and dotnet/aspnetcore#45872 sits in the backlog as "Needs: Design".

SignWeave read only `AddJsonOptions`. A backend that set, say, a `JsonStringEnumConverter` there but not in the HTTP options got clients typed for string enums, while its `IResult` actions sent numbers. Nothing reported it. The sample backend had exactly this bug.

Two option sets that differ make the API itself inconsistent: an `IResult` action reads its request body with one set and writes its response with the other.

## Decision

1. **Detect the HTTP options too.** The detector reads `ConfigureHttpJsonOptions(…)` and `Configure<T>` / `PostConfigure<T>` with T = `Microsoft.AspNetCore.Http.Json.JsonOptions`. The type argument is resolved semantically, because the MVC options class has the same simple name. Lambdas and helpers are followed the same way as for `AddJsonOptions`. Unconfigured, the HTTP options hold the web defaults (camelCase, numeric enums), like the MVC options.
2. **Compare, and warn.** When the HTTP options lead to other property names or another enum format than the REST context the client is typed with (`AddJsonOptions`, or the `serialization.rest` override), warning `SW1002` lists the affected operations. Those are the operations that return an `IResult` with a response body. The fix is on the backend: configure both from one helper.
3. **Typing is unchanged.** The client stays typed with the MVC options, which also govern every request body. Nothing is modelled per operation.
4. **No comparison without a REST registration.** Without `AddControllers` (or a `serialization.rest` override) there is nothing reliable to compare, and `SW1001` already reports the missing registration.

## Alternatives

- **Model both sets** (two REST contexts in the IR, a context per operation for request and response). A DTO used under both sets would need two generated shapes whenever they differ, because the TypeScript client has no runtime conversion. That is a large IR and output change, and it would turn a backend inconsistency into a supported feature, while request bodies would still use the MVC set.
- **Pick a set per surface** (e.g. the HTTP set when every action returns `IResult`). This is wrong for request bodies and breaks once a single action uses the other style.

**Amendment (2026-11-24):** the comparison includes the ignore condition (`DefaultIgnoreCondition`), which decides which keys a response always has (ADR 0033).

## Consequences

- **A mismatch surfaces at generation time** instead of as a wrong value at runtime. With `--warnings-as-errors` it fails the run.
- **Backends that configure both sets alike see nothing new.** If the detector can't follow one of the registrations, a false `SW1002` can appear; a warnings baseline accepts it.
- **The sample backend now configures both sets**, and a wire test checks an `IResult` endpoint.
