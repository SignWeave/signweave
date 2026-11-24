# ADR 0028: Route placeholders are read in one place: catch-all, optional and default-valued segments

Date: 2026-10-10
Status: Accepted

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

## Addendum (2026-11-24): an action's route, and an action with several

Only the first HTTP method attribute of an action was read, and its template was the action's whole route (#227). A `[Route]` on the action was ignored, so `[HttpGet, Route("first")]` and `[HttpGet, Route("second")]` were both read as the controller's route. `ActionRouteRoundTripTests` pins what attribute routing does, with ApiExplorer as the witness.

| Attributes on the action | Routes |
|---|---|
| `[HttpGet, Route("a")]` | `GET a` |
| `[HttpPost, Route("a"), Route("b")]` | `POST a`, `POST b` |
| `[HttpGet("a"), HttpGet("b")]` | `GET a`, `GET b` |
| `[HttpGet, HttpPost, Route("a")]` | `GET a`, `POST a` |
| `[HttpGet("a"), HttpPost("b")]` | `GET a`, `POST b` |
| `[HttpGet("a"), Route("b")]` | `GET a`, every method `b` |
| `[AcceptVerbs("PUT", "PATCH", Route = "a")]` | `PUT a`, `PATCH a` |
| `[AcceptVerbs("DELETE"), Route("a")]` | `DELETE a` |
| `[Route("a")]` | every method `a` |
| none | every method, at the controller's route |
| a template that starts with `/` or `~/` | replaces the controller's route |

1. **The extractor reads an action's routes as attribute routing builds them:** every attribute with a template is a route; a `[Route]` takes the HTTP methods of the attributes that have no template; without any template the controller's route is the action's.
2. **An action has one client method, for its first route:** the first in the order of the attributes that has an HTTP method a client sends. The other routes reach the same action, which is usually what an alias is for; a method per route would double the client's surface for it. `SW2014` names the route the method is for and the ones it does not call. The IR is unchanged: one `RestOperation` per action.
3. **An action without an HTTP method is left out, with `SW2015`.** The framework answers every method there, and nothing says which one a client should send. That holds only for an action that attribute routing reaches, through a template of its own or the controller's; conventional routing is not read, as before.
## Addendum (2026-11-24): overloaded actions are named by their routes

C# tells overloaded actions apart by their parameters and MVC by their routes. A client method has neither, and two operations of one name do not compile in TypeScript (TS2300), nor in .NET once they have a result type or the same parameters after the server's own are removed (#58). What the framework does is pinned by `OverloadedActionRoundTripTests`.

1. **Every overload that a client can reach is an operation with a name of its own.** The name is fixed in the extractor, so every target has the same one. The IR is unchanged: `RestOperation.Name`.
2. **An action that is the only one with its method name keeps it.**
3. **Overloads get the method name and a suffix that says what distinguishes their routes.** The first of these that gives every overload another name is used for all of them:
   - the last literal segment of the route that not all of them have: `Query` at `fast` and at `slow` is `QueryFast` and `QuerySlow`. A segment that starts with the method name is the name already: `Export` at `export-csv` is `ExportCsv`. Every letter an identifier may have is kept (`ZeigeÜbersicht`);
   - the HTTP method: `Update` for `PUT` and for `PATCH` is `UpdatePut` and `UpdatePatch`;
   - the placeholders that not all of them have, after `By` and joined with `And`: `Get` at `{id}` is `GetById`;
   - the segment and the placeholders together (`GetDetailsById`), then with the HTTP method in front of them.
4. **An overload whose route has nothing the others lack gets no suffix,** and so keeps the method name: `Get()` at the collection route stays `Get` next to `GetById`. That is the route, not the first declaration.
5. **The suffix stands before a trailing `Async` of the method name** (#228): `LoadAsync` at `{id}` is `LoadByIdAsync`, in .NET, and `loadByIdAsync` in TypeScript, which keeps the C# name otherwise.
6. **Where nothing of that tells them apart, they are numbered** in the order of their route templates, then of their HTTP methods: `Find` at `{id:alpha}` and at `{id:int}` is `Find1` and `Find2`.
7. **A derived name that another action of the controller has is not worked around.** With `Get()`, `Get(int id)` and a separate action `GetById`, another suffix would name the overloads, and an existing call of `getById(id)` would reach the other action without anyone being told. The overloads are numbered instead (`Get1`, `Get2`), and `SW2016` says so. The existing name still changes hands when such an action is added; the warning is what makes that visible.
8. **A name does not depend on the order of the declarations. It does depend on the other overloads and their routes:** adding an overload, or changing a route, can rename the others. `[ClientRename]` pins a name.
9. **`[ClientRename]` on an action names its operation,** for the targets it applies to, and such an action is no overload of its method name any more. One overload left with the name keeps it. A rename to the name of another operation fails the extraction with the name-collision error, like two types of one name. A new name that cannot be one (no identifier, a keyword) is not applied, with `SW4005`, and the action is then named like any other, as an overload too; what a rename means on a hub method, a property and elsewhere is in the addendum of ADR 0004 (#56).
10. **Of the actions for one HTTP method and one route a client reaches one at most.** Two templates are one route when they differ in nothing but the case of their text or the names of their placeholders; a constraint, an optional marker or a default value makes them different routes.
    - **Told apart by nothing:** the framework fails every request for such a route with an ambiguous match, whichever action was meant, so a client method for either could never succeed. All are left out, and `SW2010` names them.
    - **Told apart by `[Consumes]`:** the framework chooses by the content type of the request, and a generated client sends one, JSON (a multipart form for a form action). The action that consumes it is the client's, or, where none names it, the one without `[Consumes]`. The others cannot be reached with what the client sends and are left out, with `SW2018`. A client method per content type is not generated.
    - **Possibly told apart by something that is not read:** an attribute that implements `IActionConstraintMetadata`, or one of a routing or versioning namespace or assembly (`[Host]`, an API version). Calling such actions ambiguous would be a claim about the backend the extractor cannot make. The first in the order of the declarations is the client's, the others have no method, and `SW2017` says that they were not told apart.

Consequences:

- **Breaking for .NET callers of overloads that compiled:** `GetAsync()` and `GetAsync(int id)` are now `GetAsync()` and `GetByIdAsync(int id)`. In TypeScript such a client did not compile.
- **Two names in TypeScript differ in more than the case of their first letter,** which the emitter writes in lower case.
- **Not covered:** two controllers that serve one route, and an endpoint policy that is set on a controller or in the application's code and not by an attribute on the action.

## Addendum (2026-11-24): under `[ApiController]` a complex type is no path parameter

A placeholder's name is not enough to make a parameter a path parameter (#172). Under `[ApiController]` the framework infers the source of a parameter that names none in this order: a complex type from the body, a name that is in the route from the route, anything else from the query (`InferParameterBindingInfoConvention`). `InferredBindingSourceRoundTripTests` pins it, with ApiExplorer as the witness.

1. **The extractor follows that order,** for every HTTP method. A complex type named like a placeholder is the operation's body, and a complex type on `GET` or `DELETE` is one too.
2. **Complex is what MVC calls complex:** a type it cannot convert from one string (`ModelMetadata.IsComplexType`). The framework asks the type's `TypeConverter` and looks for a way to parse it. Read from the type, without running the backend's code, not complex are: the simple types of the base class library, an enum, `Uri`, a type with a public static `TryParse(string, [IFormatProvider,] out T)`, a type that implements `IParsable<T>` for itself (an explicit implementation counts), and a type with a `[TypeConverter]` on itself or a base class. A converter is taken to convert from a string, as nearly all do; whether it does is in its code. Classes, records, arrays (`byte[]` among them), collections, tuples and `object` are complex.
3. **A type the backend's own code parses is a string for a client.** The framework hands the text of a route or query value to the type's `TryParse`, `IParsable<T>` or converter, and only that code knows which texts it takes. So a path, query or header parameter of such a type is a `string` in both client families, and the caller passes the text the type parses. The model has no type for it, and it is no query object. Types the model has a primitive for (`Guid`, the date and time types, `Uri`) and enums keep their type. This holds with and without `[ApiController]`.
4. **A parameter with a model binder of its own is never an inferred body.** `[ModelBinder(typeof(X))]`, on the parameter, on its type or on a base of the type, makes the binder the parameter's source (`Custom` in ApiExplorer), and a binder reads the route and the query. Such a parameter is the path or query parameter it would be without inference. `[ModelBinder(Name = …)]` names a key, not a binder, and changes nothing here.
5. **The placeholder such a body leaves without a value stays as written** (decision 7), and `SW2012` reports it: the request still matches the route, with the placeholder's text as the route value nobody reads.
6. **An operation that needs a body on `GET` or `HEAD` is left out of the TypeScript family.** `fetch` refuses a body on these methods (a `TypeError` before anything is sent), so no generated method could work in a browser, whatever the HTTP adapter does with the rest. That holds for an inferred body and for an explicit `[FromBody]` alike. The .NET client keeps the operation and sends the body, which `HttpClient` does on .NET and refuses on .NET Framework. `SW2013` reports the action for every target and says which of the two happened.
7. **A controller without `[ApiController]` keeps the extractor's former rules:** the route name first, then a body for a complex type on `POST`, `PUT` and `PATCH`. The framework infers nothing there and never reads the body without `[FromBody]`; that difference is not part of this change.
