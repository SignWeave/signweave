# ADR 0001: Route token resolution and `RouteOptions.LowercaseUrls`

Date: 2026-07-03, extended 2026-11-24 (#57)
Status: Accepted

This record shares the number 0001 with [IR in C#, templates in Scriban](0001-ir-csharp-templates-scriban.md); it keeps it so existing links stay valid.

## Context

ASP.NET Core supports route template tokens such as `[controller]` and `[action]`
in `[Route]` attributes, and `[Route("api/[controller]")]` is common.  Before
this fix, SignWeave emitted the token verbatim: the paths had a literal
`[controller]`, which no route answers.

Additionally, ASP.NET's `RouteOptions.LowercaseUrls = true` instructs the
framework to lower-case the computed URL segments.  For a backend that sets
this option the generated client must produce lowercase paths as well.

## Decision

1. **Resolve tokens in the extraction layer.**  `RestExtractor` already computes
   the controller segment (class name stripped of `"Controller"` suffix) to
   derive the client resource name.  We reuse that segment to substitute
   `[controller]` in the route prefix (class-level `[Route]`) and per-operation
   paths (`[HttpGet("{id}")]` etc.) at extraction time, before the IR is
   written.

2. **Scope lowercasing to the substituted segment + literal text; never
   `{param}` placeholder names.**  A whole-string `ToLowerInvariant()` on the
   operation path would corrupt `{orderId}` → `{orderid}`, breaking
   parameter binding.  The literal parts of the template are lowercased when
   `LowercaseUrls=true`, a token's value included; placeholders are left intact
   (`RouteTemplate.Parse` tells the two apart).

3. **New config surface: `SignWeaveConfig.RouteOptions.LowercaseUrls`.**
   Default is `false` (matches ASP.NET's own default).  Consumers who set
   `options.LowercaseUrls = true` in their server startup must also set it in
   `signweave.yaml` so the generated client matches.

4. **`[action]` and `[area]` are resolved too (#57),** the way MVC replaces
   tokens when it reads the controllers.  `RouteTokenRoundTripTests` pins what
   the framework does.

   - **`[action]`** is the action's name: the name `[ActionName("…")]` gives,
     taken as it is, else the method's name without a trailing `Async`
     (`MvcOptions.SuppressAsyncSuffixInActionNames`, which is `true` by
     default).  A backend that turns the option off says so with the new key
     `routeOptions.suppressAsyncSuffixInActionNames: false`, as it does for
     `lowercaseUrls`.
   - **`[area]`** is the value of `[Area("…")]` on the action, else on the
     controller or the nearest base class that has one.
   - **`[controller]`** is the class name without a trailing `Controller`, in
     any case of the suffix.
   - **A token's name is matched without regard to case** (`[Controller]`,
     `[ACTION]`), and **`[[` and `]]` are a literal bracket each**, also inside
     a constraint (`{id:regex(^[[a-c]]+$)}`): the IR has the template MVC hands
     to routing, with single brackets.

5. **A prefix whose tokens depend on the action is part of the operation's
   path.**  With `[Route("api/[controller]/[action]")]` the prefix differs per
   action, and so it does for an action with an `[Area]` of its own.  Such an
   operation has its whole path in `RestOperation.Path`, as an absolute path
   (leading `/`), and where every action is like that the resource's
   `RoutePrefix` is empty.  The IR shape is unchanged; the emitters already
   join the two.

6. **A token without a known value leaves its action out, with `SW2011`.**
   That is `[area]` without an `[Area]`, and the token of any other route value
   attribute (a custom `IRouteValueProvider`), whose key and value are set in
   the attribute's own code and are not read.  MVC refuses to start with a
   token it has no value for, so a token that is left over is one SignWeave
   does not know; a path with the token as written would be wrong.

## Consequences

- **Positive:** Generated paths now match the live server, without a literal
  `[controller]`; the camelCase of `{orderId}` is preserved.
- **Positive:** Opt-in lowercasing via config keeps the default non-breaking.
- **Positive (#57):** `[action]` and `[area]` routes can be called.  Their
  paths used to contain the token as written, which no route answers.
- **Negative (minor):** Consumers must mirror their server's `LowercaseUrls`
  and `SuppressAsyncSuffixInActionNames` settings in `signweave.yaml`; mismatch
  silently produces wrong paths.  `LowercaseUrls` only changes the links the
  server writes, not what it matches, so a mismatch there still reaches the
  action; a wrong suffix setting does not.
- **Not read:** tokens of custom route value attributes (`SW2011`).  Tokens
  in a `[Route]` on an action are replaced like those of its HTTP method
  attribute (#227).
- **Deferred:** `[ProducesResponseType]` attribute reading for dynamic status
  codes (since done, ADR 0019).
