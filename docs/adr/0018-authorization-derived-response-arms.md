# ADR 0018: Derive 401/403 response arms from authorization metadata

Date: 2026-09-26
Status: Accepted

## Context

Authentication and authorization middleware answer 401 and 403 before a controller action runs. Those responses are not part of the handler's `Results<…>` union, so today the generated clients only see them in the catch-all arm. ASP.NET documents responses a handler doesn't produce itself through endpoint metadata, not through the return type. Swashbuckle, for example, adds 401 and 403 to every `[Authorize]` operation. Declaring `UnauthorizedHttpResult`/`ForbidHttpResult` in every union would be dead code in the handler. It would also drift from the attributes that actually enforce access.

`PolicyEvaluator.AuthorizeAsync` challenges (401) when authentication failed, and forbids (403) when an authenticated caller fails a requirement. A bare `[Authorize]`, or one that only sets `AuthenticationSchemes`, uses the default policy (`RequireAuthenticatedUser`). That policy can only produce 401.

## Decision

1. **Effective authorization per REST operation.** The extractor collects `[Authorize]` and every subclass of `AuthorizeAttribute` from three places: the action, the controller, and the controller's base classes. The attribute is `Inherited = true` and `AllowMultiple = true`. `[AllowAnonymous]` on the action, the controller or a base class overrides everything, matching the authorization middleware.

   **Attributes that are no `AuthorizeAttribute` (#119).** What the middleware evaluates is not the class but two interfaces, and both are collected:
   - `IAuthorizeData`, also on an attribute of the backend's own that does not derive from `AuthorizeAttribute`. Its `Policy` and `Roles` are what its code returns, so it counts as a requirement like a subclass does (decision 2): 401 and 403.
   - `IAuthorizationRequirementData` (ASP.NET Core 8): an attribute that carries its requirements itself, without a policy name. The middleware adds them to the endpoint's policy. `RequirementDataAuthorizationTests` asks a real pipeline: nobody is challenged (401), an authenticated caller that fails the requirement is forbidden (403), on the action and on the controller, and `[AllowAnonymous]` still wins. Such an attribute was not collected at all, so its operations had no derived arm.
2. **Derived arms:**
   - **401, no body:** added when the operation requires authentication.
   - **403, no body:** added when it also has an authorization requirement. A requirement means any of these: `Policy` is set; `Roles` is set; the attribute is a subclass of `AuthorizeAttribute`. Custom subclasses typically encode a policy in their constructor.
   - **Over-approximation is intended.** Policy definitions are not resolved, so a named policy that only requires an authenticated user still yields a 403 arm. An arm that never occurs is harmless; a missing one is the bug this ADR fixes.
3. **Merging:** derived arms merge with the handler arms by status under ADR 0017. A handler's `ForbidHttpResult` and a derived 403 become one arm. A handler 403 with a body plus a derived bodyless 403 become one arm with an optional body.
4. **Single-response operations become unions.** Under ADR 0013, an operation with one response keeps a bare `T`/`void` return and throws on non-2xx. An authenticated operation now has at least two statuses, so it gets the discriminated result like any other multi-status operation. The same attribute therefore always produces the same contract, whatever the handler signature looks like.
5. **Out of scope:**
   - SignalR hubs: hub authorization acts on the connection or the invocation, not on per-operation statuses (#46).
   - Authentication requirements that attributes don't reveal, i.e. a global `FallbackPolicy` or `RequireAuthorization()` conventions (#53).
   - Surfacing *which* requirement guards an operation.
   - 429 from rate limiting.

A second kind of derived arm was added later: the 400 of `[ApiController]`'s automatic model validation (ADR 0035).

## Consequences

- **Typed 401/403:** authenticated endpoints expose them in every target.
- **Breaking change:** single-response `[Authorize]` operations change from a bare return type to a status union, and callers must handle the statuses. Samples that relied on exceptions for 401 must be migrated.
- **Global requirements are invisible:** apps that require authentication only through a fallback policy get no derived arms until #53.
- **Bodies are not modelled:** a 401/403 that carries a body anyway (e.g. `UseStatusCodePages` with `AddProblemDetails`) is described as bodyless; see #53. (ADR 0032 has since added that body: with status code pages that write ProblemDetails, an error arm without a body gets an optional `ProblemDetails` body.)
