# ADR 0001: Route token resolution and `RouteOptions.LowercaseUrls`

Date: 2026-07-03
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
   parameter binding.  The implementation uses a `Regex.Replace` with two
   capture groups — `(\{[^}]+\})` for placeholders (left intact) and `([^{]+)`
   for literal segments (lowercased when `LowercaseUrls=true`).

3. **New config surface: `SignWeaveConfig.RouteOptions.LowercaseUrls`.**
   Default is `false` (matches ASP.NET's own default).  Consumers who set
   `options.LowercaseUrls = true` in their server startup must also set it in
   `signweave.yaml` so the generated client matches.

4. **`[action]` and `[area]` tokens are out-of-scope.**  Neither token is used
   in that backend, and handling them would require additional context
   (action method name, area registration).  A future ADR / issue will cover
   them.

## Consequences

- **Positive:** Generated paths now match the live server, without a literal
  `[controller]`; the camelCase of `{orderId}` is preserved.
- **Positive:** Opt-in lowercasing via config keeps the default non-breaking.
- **Negative (minor):** Consumers must mirror their server's `LowercaseUrls`
  setting in `signweave.yaml`; mismatch silently produces wrong paths.
  Documentation updated accordingly.
- **Deferred:** `[action]` / `[area]` resolution; `[ProducesResponseType]`
  attribute reading for dynamic status codes.
