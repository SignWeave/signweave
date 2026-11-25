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
   - SignalR hubs: hub authorization acts on the connection or the invocation, not on per-operation statuses (#46). (Note: see the addendum below.)
   - Authentication requirements that attributes don't reveal, i.e. a global `FallbackPolicy` or `RequireAuthorization()` conventions (#53).
   - Surfacing *which* requirement guards an operation.
   - 429 from rate limiting.

A second kind of derived arm was added later: the 400 of `[ApiController]`'s automatic model validation (ADR 0035).

## Consequences

- **Typed 401/403:** authenticated endpoints expose them in every target.
- **Breaking change:** single-response `[Authorize]` operations change from a bare return type to a status union, and callers must handle the statuses. Samples that relied on exceptions for 401 must be migrated.
- **Global requirements are invisible:** apps that require authentication only through a fallback policy get no derived arms until #53.
- **Bodies are not modelled:** a 401/403 that carries a body anyway (e.g. `UseStatusCodePages` with `AddProblemDetails`) is described as bodyless; see #53. (ADR 0032 has since added that body: with status code pages that write ProblemDetails, an error arm without a body gets an optional `ProblemDetails` body.)

## Addendum (2026-11-25): authorization of hubs (#46)

`[Authorize]` and `[AllowAnonymous]` on a hub and its methods reached no generated client. `HubAuthorizationPremiseTests` connects to a hosted hub with a SignalR connection of its own, and `HubAuthorizationRoundTripTests` does the same with the generated TypeScript and .NET clients:

| The hub | The client observes |
|---|---|
| `[Authorize]` on the hub, no token | the negotiation is answered 401; no connection exists. TypeScript: `start()` rejects with `FailedToNegotiateWithServerError` ("… Status code '401'"), the same error type as for a network error. .NET: `HttpRequestException` with `StatusCode` 401; for a network error the status is null |
| `[Authorize(Roles = "admin")]` on the hub, a user without the role | 403 on the negotiation |
| a fallback policy that requires an authenticated user, a hub without attributes | 401 on the negotiation |
| `[Authorize(Roles = "admin")]` or `[Authorize(Policy = …)]` on a method, a user who fails it | the call fails with `HubException` / an `Error`: "Failed to invoke 'Admin' because user is unauthorized"; the connection stays open |
| `[Authorize]` on a method of a hub without one, no token | the connection is made; that call fails as above |
| `[AllowAnonymous]` on a method of an authorized hub | the method can be called, by a caller who can connect: an anonymous caller still gets 401 on the negotiation |

1. **The IR has the effective authorization of a hub and of each hub method** (`HubContract.Authorization`, `HubMethod.Authorization`, `HubAuthorization`; IR additions), collected as for an operation (decision 1): `IAuthorizeData` and `IAuthorizationRequirementData` on the hub class and its base classes, and on the method.
   - **Connecting** requires the class's attributes, else the fallback policy (ADR 0032); `[AllowAnonymous]` on the class wins over both.
   - **A call** requires the class's and the method's attributes; `[AllowAnonymous]` on the method skips the check. The fallback policy guards the endpoint, not a call.
   - The requirements are recorded in words, by what the attributes say: a role set, a policy name, an attribute of the backend's own. Policies are not resolved, as for the 403 arm.
2. **The generated hub clients say it in their doc comments**, in all four targets: on the hub client's interface (and `use<Hub>Hub`) what connecting requires and how a refusal shows; on a method what it requires beyond that, and that a refused call throws while the connection stays.
3. **No result type for an invocation.** A refused call throws, as every failed SignalR call does; that is how both clients of SignalR report it.
4. **A refused connection can be told from a network error.** .NET: by `HttpRequestException.StatusCode`, as SignalR's client throws it; nothing is added. TypeScript: SignalR keeps the status only in the error's message, so `hub-client.ts` exports `refusedStatus(error): 401 | 403 | undefined`, for a `start()` of one's own and for the `error` of the Vue composable and the React hook. It is emitted with every hub client, since not every requirement is seen (below).
5. **A token can be supplied wherever the wrapper builds the connection:** `accessTokenFactory` of `use<Hub>Hub`, `AccessTokenProvider` of the .NET façade (both existed). Nothing checks before a start that one is configured: a token can be missing at run time anyway, and the server's answer says so.
6. **Not read:** `MapHub<T>(…).RequireAuthorization(…)` and other conventions on a hub endpoint; a fallback policy the detector cannot read is no requirement here, as for operations (SW2009 is reported there).

