# ADR 0028: Route placeholders are read in one place: catch-all, optional and default-valued segments

Date: 2026-10-10
Status: Proposed

## Context

Three regular expressions read route placeholders: one in the extractor and one in each REST emitter. Each knew `{name}` and `{name:constraint}` and nothing else (#153):

- The extractor took `*path`, `**rest` and `page=1` for the placeholder's *name*, so the action parameter matched no route value and became a query parameter.
- The emitters did not recognise `{*path}`, `{**rest}`, `{id?}` or `{page=1}` and left them in the request path as written.
- Names were compared case-sensitively, although ASP.NET Core matches `{OrderId}` to a parameter `orderId`.
- Only the action's template was read. A placeholder in the controller's `[Route]` prefix was never a path parameter.

The clients compiled (or, for `{id?}` in .NET, did not) and sent requests that could not reach the action. The emitters have to agree with the extractor on what a placeholder is, and on what to send for the kinds that are not a single required segment.

## Decision

1. **One parser.** `RouteTemplate.Parse` splits a template into literal text and placeholders, and reads a placeholder's name, its catch-all prefix (`*`, `**`), its optional marker (`?`) and whether it has a default (`=`). An `=` or `?` inside a constraint's arguments does not count, and doubled braces are literal. It is a source file shared by the extractor and both emitters, not public API. The IR is unchanged: `RestOperation.Path` keeps the template as written.
2. **Names match without regard to case,** as in ASP.NET Core.
3. **The controller's prefix counts,** unless the action's template is absolute and replaces it.
4. **A catch-all value is sent segment by segment.** The value is the rest of the path, so its `/` stay and each segment is percent-encoded: `docs/a b.txt` becomes `docs/a%20b.txt`. `{*path}` and `{**path}` are sent alike; they differ only in how the *server* generates links.
5. **A segment the server can do without is left out when the caller passes no value,** together with the `/` before it. That applies to an optional, default-valued or catch-all placeholder whose parameter is nullable or has a default value. A parameter the caller cannot leave out is always sent, also for `{page=1}`.
6. **An optional route parameter follows the required parameters** in the client method's signature (after the body, before the optional query parameters), as TypeScript and C# both require.
7. **A placeholder without a path parameter stays in the path as written,** e.g. when no action parameter has its name. That is unchanged.

## Consequences

- **Catch-all, optional and default-valued routes work** in the TypeScript family and in .NET.
- **Breaking for operations that were broken:** their parameter moves from the query to the path, and an optional route parameter moves behind the required ones. A parameter that matched its placeholder only by case, or sat in the controller's prefix, moves from the query to the path too.
- **A value with a `/` in a plain `{name}` segment is sent as `%2F`.** ASP.NET Core does not decode `%2F` in a route value, so such an action receives `%2F`; a catch-all is the template for values with slashes.
- **.NET:** the generated method's own `path` local is named `__path` when a parameter is called `path`.
