[Documentation](../README.md) › Reference

# Routes and URL values

How an action's route and its parameters become the path and the query of a request. The rule behind all of it: a value is written into a URL the way ASP.NET Core's model binding reads it, which is not the way the JSON serializer writes it ([ADR 0029](../adr/0029-url-values.md)).

## Controllers and actions

A client has one method per action of a controller, with the route ASP.NET Core serves the action at. The extractor reads both the way MVC's application model does.

### Which controllers

A class is a controller as MVC's `ControllerFeatureProvider` decides, which a hosted backend pins: a public class that is not nested, not abstract and not generic, whose name ends with `Controller` or that has `[Controller]` (which `ControllerBase` and `[ApiController]` bring), and that has no `[NonController]`, also not inherited from a base class. Such classes of the backend project, and those of the projects it references (#259), are generated. `AddControllers()` makes the entry assembly and every referenced assembly that references MVC an application part, so a class library with a controller is served without any line of the backend's (a hosted test pins it); its controllers are generated like the backend's own, with its types and the usual filters.

- **A controller of a package or a DLL** is served as well, but its source is not read: no client has it, and warning `SW2032` names it.
- **`ConfigureApplicationPartManager`** can take a part out again, or put others in; what it does is in the application's code and is not read. Where the backend calls it, warning `SW2033` names each referenced project whose controllers are generated, once, with the `exclude` pattern for them. Leave out a controller the application does not serve with the target's `exclude` (`"MyCompany.Admin.**"`), or `[ClientExclude]` on it.
- **`AddApplicationPart(typeof(X).Assembly)`** adds an assembly the backend does not reference as a project or a package; its controllers are not read either.
- **A controller or a type of a referenced project with the name of one of the backend's** is a [name collision](configuration.md#name-collisions), which stops the generation; the error names the `exclude` pattern that leaves the referenced one out, and the renames.

### What a controller inherits

- **Actions of a base class** are methods of the client of every controller derived from it, also from a generic base class (`CrudController<T>`), whose parameters and results then have the type argument. An overridden action is there once.
- **Not an action,** as in MVC: a method with `[NonAction]` or an override of one, a generic method, a static one. A generic controller class is no controller and has no client; its actions are in the clients of the controllers derived from it.
- **The controller's route** is the `[Route]` of the nearest class that declares one, from the controller up. It replaces those of the classes below it and is not combined with them. Of several `[Route]`s on that class, under each of which MVC serves the actions, the client uses the first.
- **An override** has the attributes of the action it overrides, and its parameters those of the parameters there: `[FromQuery]`, `[FromRoute(Name = …)]`, response annotations, `[Authorize]`, `[AllowAnonymous]`. An attribute that is declared as not inherited (`[Obsolete]`) stays with the method that has it. Without a route attribute of its own, an override has the route of the method that declared the action first; with one, its own replaces it.

### An action's route

An action's route is what attribute routing makes of its `[Route]` and its HTTP method attributes together ([ADR 0028](../adr/0028-route-placeholders.md)).

| Attributes on the action | Routes in ASP.NET Core | The client method requests |
|---|---|---|
| `[HttpGet("a")]` | `GET a` | `GET a` |
| `[HttpGet, Route("a")]` | `GET a` | `GET a` |
| `[HttpPost, Route("a"), Route("b")]` | `POST a`, `POST b` | `POST a` |
| `[HttpGet("a"), HttpGet("b")]` | `GET a`, `GET b` | `GET a` |
| `[HttpGet, HttpPost, Route("a")]` | `GET a`, `POST a` | `GET a` |
| `[AcceptVerbs("PUT", "PATCH", Route = "a")]` | `PUT a`, `PATCH a` | `PUT a` |
| `[HttpGet("a"), Route("b")]` | `GET a`, every method at `b` | `GET a` |
| `[Route("a")]`, or no attribute | every method | nothing: left out |

- **`[Route]` gives the template,** and the HTTP method attributes without a template of their own give the method. A template that starts with `/` or `~/` replaces the controller's route.
- **Several routes, one method:** an action has one client method, for its first route in the order of the attributes that has an HTTP method. The other routes reach the same action. Warning `SW2014` names the routes the client does not call.
- **No HTTP method:** ASP.NET Core answers every method for such an action, and nothing says which one a client is to send. The action is left out, with warning `SW2015`. Add `[HttpGet]`, `[HttpPost]` or the attribute of the method it is for; mark a public method that is no action `[NonAction]`.
- **Conventional routing** (`MapControllerRoute`) is not read: an action that no attribute route reaches is not part of a client. Warning `SW2031` names it when it has an HTTP method attribute ([below](#where-a-parameter-is-read-from)).

### Overloaded actions

C# tells overloads apart by their parameters, ASP.NET Core by their routes. A client method has neither, so every overload a client can reach gets a name of its own, derived from what distinguishes its route (ADR 0028).

| Actions | Client methods |
|---|---|
| `Get()` at `items`, `Get(int id)` at `items/{id}` | `get`, `getById` |
| `Query(…)` at `search/fast` and at `search/slow` | `queryFast`, `querySlow` |
| `Update(…)` for `PUT` and for `PATCH` at `items/{id}` | `updatePut`, `updatePatch` |
| `Get(id)` at `items/{id}`, `Get(id, full)` at `items/{id}/details` | `get`, `getDetails` |
| `LoadAsync()` at `items`, `LoadAsync(int id)` at `items/{id}` | `loadAsync`, `loadByIdAsync` |
| `Find(int id)` at `{id:int}`, `Find(string id)` at `{id:alpha}` | `find1` (`{id:alpha}`), `find2` (`{id:int}`) |

- **What names an overload,** in this order; the first that gives every overload of the name another name is used for all of them: the last literal segment of the route that not all of them have; the HTTP method; the placeholders that not all of them have, after `By` and joined with `And`; the segment and the placeholders together; those with the HTTP method in front. Where none tells them apart, they are numbered in the order of their route templates.
- **An overload whose route has nothing the others lack keeps the method's name.** An action that is the only one with its name always does.
- **The suffix stands before a trailing `Async`.** In .NET the methods above are `GetAsync`, `GetByIdAsync`, `LoadAsync`, `LoadByIdAsync`.
- **A suffix that starts with the method's name takes its place:** the overload `Export` at `export-csv` is `exportCsv`, not `exportExportCsv`.
- **Names can change:** a derived name depends on the other overloads and their routes, so adding an overload or changing a route can rename the others. It never depends on the order of the declarations. `[ClientRename("…")]` on an action pins its name, and such an action is no overload of its method name any more.
- **A derived name that another action has:** with `Get()`, `Get(int id)` and a separate action `GetById`, the overloads are numbered (`get1`, `get2`) and warning `SW2016` says so. They are not given other derived names, because a call of the existing name would then reach another action without anyone being told.
- **Actions with the same HTTP method and route** (templates that differ only in the case of their text or the names of their placeholders are one route): a client reaches one of them at most.
  - Told apart by nothing, ASP.NET Core fails every request for the route with an ambiguous match. None of them has a client method (`SW2010`).
  - Told apart by `[Consumes]`, the one that takes what a client sends has a method: JSON, or a multipart form for a form action; where none names it, the one without `[Consumes]`. The others are left out (`SW2018`).
  - With an attribute that may tell them apart in a way that is not read (an action constraint, `[Host]`, an API version), the first in the order of the declarations has a method and the others have none (`SW2017`).

### Route tokens

The tokens of a template are replaced as ASP.NET Core replaces them ([ADR 0001](../adr/0001-route-token-resolution.md)).

| Token | Replaced by |
|---|---|
| `[controller]` | The controller's class name without a trailing `Controller`. |
| `[action]` | The action's name: what `[ActionName("…")]` says, else the method's name without a trailing `Async`. |
| `[area]` | The value of `[Area("…")]` on the action, else on the controller or the nearest base class that has one. |

- **A token's name is matched without regard to case** (`[Controller]`), and `[[` and `]]` are a literal bracket each, also in a constraint (`{id:regex(^[[a-c]]+$)}`).
- **The `Async` suffix:** ASP.NET Core leaves it out of an action's name unless the backend sets `MvcOptions.SuppressAsyncSuffixInActionNames = false`. SignWeave reads that from the source (#380): an assignment of a constant in the options of `AddControllers`, `AddMvcOptions`, `Configure<MvcOptions>` and the like, or in a class that implements `IConfigureOptions<MvcOptions>`, also in a referenced project, where the startup code always runs it. Where it may run (a condition, an environment's own `Configure…Services`, a lambda in a variable) or has a value that is no constant, the suffix is left out as by default and warning `SW2040` asks for `routeOptions.suppressAsyncSuffixInActionNames`: a path with the wrong name is answered with 404. The key wins over what is read. Options bound from configuration and a package that sets the switch are not seen. A name from `[ActionName]` is taken as it is.
- **A token without a known value:** `[area]` without an `[Area]`, or the token of a route value attribute of your own. ASP.NET Core does not start with such a template, so the path cannot be generated: the action is left out, with warning `SW2011`.

## Path parameters

A route placeholder (`{id}`) in an action's template, or in the controller's `[Route]` prefix, becomes a parameter of the client method. Names match as in ASP.NET Core, without regard to case. Every value is percent-encoded.

| Template | Client call | Request path |
|---|---|---|
| `orders/{id}`, `orders/{id:guid}` | `get("a b/c")` | `/orders/a%20b%2Fc` |
| `files/{*path}`, `files/{**path}` | `file("docs/a b.txt")` | `/files/docs/a%20b.txt` |
| `drafts/{id?}` with `string? id = null` | `draft()` | `/drafts` |
| | `draft("x")` | `/drafts/x` |
| `pages/{page=1}` with `int page` | `page(2)` | `/pages/2` |
| `files/{name}.{ext?}` with `string? ext = null` | `file("report")` | `/files/report` |
| | `file("report", "txt")` | `/files/report.txt` |

- **Catch-all placeholder:** the value is the rest of the path, so the `/` between its segments stay and each segment is encoded.
- **Optional and default-valued segments:** the segment is left out when the caller passes no value. That needs a parameter the caller *can* leave out (nullable, or with a default value); a non-nullable one is always sent. ASP.NET Core matches a missing segment only at the end of the path, and of several optional segments at the end an earlier one needs a value when a later one has one.
- **A parameter the route needs is required:** where the route does not match without the value (`mid/{x?}/tail`, `def/{x=1}/tail`, `typed/{name}.{ext=txt}`), the parameter is a required one of the client method, although the action declares it optional: `mid(x: string | null)`, in .NET `MidAsync(string? x)`. Whether it admits `null` is the action's business and stays; a call with `null` is refused, as below.
- **An optional placeholder behind a dot** (`files/{name}.{ext?}`) is left out together with the dot: without a value for `ext` the request is `/files/report`, which ASP.NET Core matches, and not `/files/report.`, which it does not. That holds wherever the segment stands (`docs/{name}.{ext?}/meta`). The value before the dot is then its segment alone and is checked like one: `.` and `..` are refused for it.
- **A placeholder the action has no parameter for** is left out where the route matches without it: `fmt/{id}.{format?}` for `Get(int id)` is requested as `/fmt/5`, and so is an optional or default-valued segment at the end. Where the route needs it, for example a `{tenant}` in the controller's `[Route]` that the action reads from the route data, it is sent as written, and warning `SW2012` says so. Give the action a parameter of that name.
- **Order:** parameters without a default come first, so an optional path parameter follows the required ones and the body. The whole order of a TypeScript method is in [The parameters of a method](typescript-client.md#the-parameters-of-a-method).
- **Explicit names:** a parameter keeps its C# name in the client method, and its value goes where model binding reads it. `[FromRoute(Name = "id")] int orderId` fills `{id}`, and `[FromQuery(Name = "q")] string term` is sent as `?q=…`.
  - `[ModelBinder(Name = …)]` says no source. Under `[ApiController]` the framework then decides by the parameter's own name: a placeholder of that name makes it a route value, anything else a query value, read under the explicit name. A plain controller looks the explicit name up in the route, then in the query. The clients send what the framework reads.
  - A parameter whose value cannot reach the action is left out of the client method with warning `SW2008`: a route value under a name no placeholder has, and the second of two parameters that read one key. Where a placeholder has the parameter's own name and no other parameter fills it (`[FromRoute(Name = "nope")] int id` at `{id}`), the parameter stays in the client method, because the route needs the segment. The action does not get the value there either, and `SW2008` says so.
- **Enums:** a path or query value is sent by its C# member name (`NextDay`), which is what model binding reads. It does not read the JSON wire name (`next_day`, or a `[JsonStringEnumMemberName]`). In TypeScript you still pass the wire name, as everywhere else; the client looks the member name up (ADR 0029). This holds in a path, a query and a header, inside objects and collections, and for the keys and values of a dictionary. In a form it holds from TypeScript; the .NET client writes an enum there by its number, which model binding reads as well, and only the keys and values of a dictionary by name ([Files and forms](files.md)). An `[EnumMember]` value needs nothing: System.Text.Json ignores it, so the wire name never is that text (#311). An enum with a `[TypeConverter]` of its own is the one case the client cannot know: the server reads it only through that converter, which may refuse the name and the number alike. Such an enum is sent as any other enum, with the warning `SW2026`. An enum whose member names differ only in case (`Mode`, `mode`) is sent by its number: model binding matches a name without regard to case and would take the first member. Behind a route constraint that only a name passes (`{mode:alpha}`) the name is still sent, and the first member that matches without regard to case arrives; no text passes that route for the others.
  - **An enum the server writes as a number** is sent as that number from TypeScript, and by its member name from .NET, except in a form, where .NET sends the number too. Model binding reads both, as long as the number is one of the enum's own: it refuses any other with 400, and so every value of an enum without members.
  - **Behind a route constraint** both clients send the form that matches the route. The generator evaluates the built-in constraints for the enum's own numbers and names: `{status:int}`, `{status:range(0,9)}`, `{status:maxlength(1)}` or `{status:regex(^[[0-9]]+$)}` get the number, `{status:alpha}`, `{status:minlength(2)}` or `{status:regex(^[[A-Z]])}` the member name. Where both forms pass, or a constraint is one of your own, the default above stays.
- **Bytes:** a `byte[]` path or query parameter is one Base64 value, which is what model binding reads; a value per byte is refused with 400. In TypeScript its type is `string` and you pass the Base64 text; in .NET it is a `byte[]`, and the client encodes it. A Base64 text can contain `/`, which ASP.NET Core does not decode in a route value, so such a value does not arrive as a path value: prefer the query for bytes.
- **No bytes cannot be sent in a URL or a form** (#237). Their Base64 text is empty, and model binding binds nothing from an empty value (`BytesPremiseTests` asks it): a required `byte[]` parameter is missing (400, "The q field is required."), an optional one is not bound either and `[ApiController]` answers 400 without naming an error, and a member of a query object or a form record is `null`. An empty path value is refused before the request ([ADR 0030](../adr/0030-refused-path-values.md)). The clients send what they are given, so send `null` (or leave the parameter out) for no value, and an empty array in a JSON body, where it is the string `""` and arrives as no bytes.
- **Refused values:** a value that can never be a route value is refused before the request, because the request would reach another route (ADR 0030). TypeScript throws a `RangeError`, .NET an `ArgumentException`.
  - No value (`null`, `undefined`, empty) for a segment the route needs.
  - `.` or `..` as a whole segment, also as one segment of a catch-all value: a URL resolves them instead of sending them. As part of a segment they are sent (`v{version}` with `..` is `v..`).
  - A leading `/` in a catch-all value that starts the path (`{**rest}` without a prefix): it would name another root, or another host.

## What is a parameter of the client method

A parameter of an action is a parameter of the client method when a request supplies its value. In TypeScript a query value that is no object and a header value are members of one parameter, the params object: `list({ page: 2 })` ([The parameters of a method](typescript-client.md#the-parameters-of-a-method)). What this page says about a parameter of the client method holds for such a member as well.

- **Supplied by the framework, never by a request:** `CancellationToken`, `HttpContext`, `HttpRequest`, `HttpResponse`, `ClaimsPrincipal`, and a parameter with `[FromServices]` or `[FromKeyedServices]`. They are not in the client method.
- **A service that is injected without an attribute:** since .NET 7 a registered service needs no `[FromServices]`. A parameter whose type is an interface or an abstract class, without a polymorphism declaration (`[JsonPolymorphic]`, `[JsonDerivedType]`) and without an attribute that names a source, is taken for one: neither the serializer nor model binding can create such a type, so a request cannot supply it. `IHttpContextAccessor` is one of them. Collection interfaces (`IReadOnlyList<T>`, `IDictionary<,>`) are parameters like any other, and `IFormFile`, `IFormFileCollection` and `IFormCollection` are the request's form.
- **Required or optional:** a parameter without a C# default has to be passed; one with a default may be left out, and is then not sent. **`[BindRequired]` and `[Required]` on a parameter make it required whatever its default:** for `List([BindRequired] int page = 1)` and `List([Required] int? page = 1)` the framework refuses a request without the value, so a caller has to give it: `list({ page })`, in .NET `ListAsync(page)`. That holds for a query, header, path and form parameter, with and without `[ApiController]` (ADR 0033, addendum). Such a parameter is not nullable either: a null is not sent, so `[Required] int? page` is `page: number` / `int page`. The fields of a form follow the same rule: `[Required] int? Count` or `[BindRequired] string? Title` in an upload DTO is a required key that is not nullable. A member of a query object follows its type's [request shape](request-and-response-shapes.md#optional-fields), where `[BindRequired]` does the same.
- **A service of a concrete class** (a `DbContext`, a class of your own) is recognised by its registration, which SignWeave reads from the source like the other settings of `Program.cs`. Under `[ApiController]` a parameter that names no source and whose type is registered is injected by the framework, and is not in the client method.
  - **Read:** `AddScoped`, `AddTransient`, `AddSingleton` and their `TryAdd…` forms (`<T>()`, `<TService, TImplementation>()`, with a factory or an instance, and with `typeof`); `new ServiceDescriptor(typeof(T), …)` and `ServiceDescriptor.Scoped`, `Transient`, `Singleton`, `Describe`; `AddDbContext<T>()`, `AddDbContextPool<T>()`, `AddDbContextFactory<T>()`, `AddPooledDbContextFactory<T>()`; `AddHttpClient<T>()`, and `HttpClient` itself after any `AddHttpClient`; a generic registered unbound (`AddScoped(typeof(Repository<>))`).
  - **Only a registration that runs counts:** one in `Program.cs` (or `Main`), in a class named `…Startup`, or in a method those call, however deep and also in a project the backend references (`services.AddBackend()`). A registration in a method nobody calls is not in the container, and its type stays a parameter. A condition around a registration is not evaluated: it counts. A class library without a program is taken as called by its host: every registration in it counts.
  - **The service type counts, as in the container:** after `AddScoped<IStore, Store>()` a parameter of type `Store` is not injected, and neither is the type of `AddHostedService<T>()` or of a keyed registration without `[FromKeyedServices]`. The framework reads such a parameter from the body, and so does the client; warning `SW2052` names it.
  - **Seen and not read:** a registration whose type is in a variable (`AddScoped(type)`) and assembly scanning (`Scan(…)`). `SW2052` says so once per run, with the subject `services`: what was read may be incomplete.
  - **Not seen:** a registration made by a package's own method (`AddMediatR(…)`, a `DbContext` registered by a library), and one made in another container.
  - **Nothing is guessed.** A parameter whose type is not registered as far as the source says stays a parameter of the request, as the framework would read it. Where it looks like a service (it derives from `DbContext`, or its constructor takes something that is no property of it, so that nothing could create it from a request), `SW2052` says so. Mark it `[FromServices]`, which always decides.
  - **An injection that could be a mistake is said.** Where a registered type is one a request could supply as well (a class of yours with a constructor without parameters and settable members, such as a settings object) and the operation has no body, `SW2052` names the parameter: the operation has no body because of the registration. `[FromServices]` or `[FromBody]` on the parameter says which it is. A service with dependencies, a `DbContext`, and a service next to a real body are left out without a word.
  - **What an operation loses with the parameter:** where the service was taken for the body, the operation has none now. Its method has one parameter less, the service's type is not generated, and without a body it has no 400 arm for model validation unless something else gives it one ([Responses](responses.md)).
  - **Without `[ApiController]`** the framework injects nothing without an attribute: it creates an object of the parameter's type itself and binds it from the request. A registered type stays a parameter there, with `SW2052`.
  - **`ApiBehaviorOptions.DisableImplicitFromServicesParameters = true`** turns the injection off, and is read: a registered type is then the body again (`SW2052`).

### Where a parameter is read from

An attribute that names a source decides: `[FromRoute]`, `[FromQuery]`, `[FromHeader]` ([Header parameters](#header-parameters-fromheader)), `[FromBody]`, `[FromForm]`. Without one, a controller with `[ApiController]` (on the class, a base class or the assembly) lets the framework infer the source, and the client sends the value where the framework reads it:

| The parameter | Read from | In the client method |
|---|---|---|
| has a complex type | the request body, on every HTTP method, also when its name is a route placeholder | the body |
| has another type, and its name is a route placeholder | the route | a path parameter |
| anything else | the query | a query parameter |

- **Complex** is what MVC calls complex: a type it cannot convert from one string. Classes, records, arrays (`byte[]` among them), collections, tuples and `object` are complex. Not complex are an enum, the simple types of the base class library (numbers, `string`, `Guid`, `Version`, the date and time types, `Uri`), and a type the backend's own code parses, as below.
- **A type the backend parses itself is a `string` in the client:** one with a public static `TryParse(string, out T)` (with or without an `IFormatProvider`), one that implements `IParsable<T>` (an explicit implementation counts), and one with a `[TypeConverter]` on itself or a base class. The framework hands the text of the route or query value to that code, and only it knows which texts it takes, so the caller passes that text. This holds with and without `[ApiController]`.
- **A model binder of its own** (`[ModelBinder(typeof(X))]` on the parameter, on its type or on a base of the type) is the parameter's source. Such a parameter is never an inferred body; it is the path or query parameter it would be otherwise. In the query, without a source attribute, it is a `string`; with `[FromQuery]` it is sent as the default binder reads it. Either way warning `SW2023` says that only the binder knows what it reads (#290).
- **A body whose name is a route placeholder:** for `[HttpPost("{item}")] Save(Item item)` the client sends `item` as the body. Nothing fills the placeholder then, and it is sent as written (`/items/{item}`), which the route still matches; warning `SW2012` says so. Put `[FromRoute]` on the parameter to read it from the route.
- **A body the server does not need** can be left out (#337): `poke(id, body?: LanternDraft | null)`, in .NET `PokeAsync(int id, LanternDraft? body = null, …)`. Without it, or with `null`, the request has neither a body nor a `Content-Type`, and the action gets `null`, or the C# default of its parameter. This is the same with and without `[ApiController]`:

  | The body parameter | In the client |
  |---|---|
  | `Item?`, `int?`, `List<int>?`, with or without `= null` | optional |
  | Any type with a C# default (`int count = 5`) | optional |
  | `EmptyBodyBehavior = EmptyBodyBehavior.Allow` on a value type, or on a reference in code without nullable annotations | optional |
  | `[Required]`, or `EmptyBodyBehavior.Disallow`, also on an `Item?` | required |
  | Any other, also a reference in code without nullable annotations | required |

  - **Required all the same:** where another action answers the same method and route, also one the client leaves out. `[Consumes]` tells the two apart by the content type, and a request without a body has none: the server would answer it with an error, or run the other action.
  - **The place in the method** is that of a required body. Where a required parameter follows it (the `params` object in TypeScript, a header parameter in .NET), pass `null` for no body: `order(id, null, { count: 2 })`.
  - **Not read:** `MvcOptions.AllowEmptyInputInBodyModelBinding`. With it the server accepts more requests without a body than the client lets you send.
  - **Before .NET 7** the framework did not look at the `?`. A backend on such a version refuses a request without a body for an `Item?` too, so pass one there.
- **A body on `GET` or `HEAD`:** `[HttpGet] Search(Filter filter)` and `[HttpGet] Get(int[] ids)` read a body, and so does an explicit `[FromBody]` there. A browser cannot send one: `fetch` refuses a body on these methods. In `typescript`, `vue` and `react` such an operation is left out of the client. The .NET client keeps it and sends the body; on .NET Framework `HttpClient` refuses that too. Warning `SW2013` reports the action for every target. Read the parameter from the query (`[FromQuery]`) instead.

**Without `[ApiController]`** the framework infers nothing, and it never reads a body without `[FromBody]`. A parameter that names no source is bound from a form, the route and the query, in that order, on every HTTP method. `[ApiController]` is the attribute itself, one derived from it, or any attribute that implements `IApiBehaviorMetadata`, on the class, a base class or the assembly.

| The parameter | Read from | In the client method |
|---|---|---|
| is an object (a class or a record with members) | its members, each from a form, the route or the query | one parameter; its members are sent as form fields on `POST`, `PUT` and `PATCH`, and as a [query object](#query-objects-fromquery-on-an-object) on the other methods |
| is a value, a collection of values or a `byte[]`, and its name is a route placeholder | the route | a path parameter |
| is a value, a collection of values, a dictionary of values or a `byte[]` otherwise | the query | a query parameter |
| is a collection of objects, a dictionary of objects, an `IReadOnlyDictionary` or `object` | indexed keys, or nothing | left out, with warning `SW2030` |

- **An object is sent member by member,** under the keys and with the prefix rule of a `[FromQuery]` object, and it stays one parameter of the method (`create(filter)`, `CreateAsync(filter)`). A JSON body would not be read: the action would get an object with its defaults.
  - **On `POST`, `PUT` and `PATCH` the members are the fields of a `multipart/form-data` body.** That keeps a password or a long text out of the URL, and the form is what the binder asks first. An object without any value to send has no body at all, because ASP.NET Core refuses the multipart body that .NET writes for a form without a part.
  - **On `GET`, `DELETE` and the other methods they are the query.**
  - **Next to a `[FromBody]` parameter** the JSON is the body, and the object stays in the query.
  - **Next to a file** (`IFormFile file, Meta meta`) the members are fields of the same form.
  - **A member a flat form or query cannot carry** is left out, with `SW2005` for a form and `SW2007` for a query.
- **A route value is read before the query,** but after a form. Where the object is in the query and the route has a value with the name of one of its members, the client sends the object behind its prefix (`item.Id=7`), where the binder reads the query. That holds for a placeholder (`item/{id}` for `Save(Item item)`) and for the route values every action has: `action`, `controller`, and `area` under `[Area]`. A route value with the parameter's own name is taken for the prefix by the binder, in a form as well. A placeholder nothing fills is sent as written, with warning `SW2012`.
- **`[Bind]`:** `[Bind(Prefix = "p")]` is the prefix, like an explicit name. `[Bind("Page", "Text")]`, on the parameter or on the type, names the members the binder sets; the client sends only those. The others stay members of the generated type, which other operations use too.
- **What neither carries** is no parameter of the client method, and `SW2030` names it. Put `[FromBody]` on the parameter, or `[ApiController]` on the controller, to have it read from the JSON body.
- **Framework types:** a value or a collection of values of a framework type that the client does not generate is sent from the query as its text. A type model binding reads from one text (`IPAddress`, `Version`, `char`, `CultureInfo`) is a `string` in the client. An enum (`DayOfWeek`, `HttpStatusCode`, also one of the backend that the configuration excludes) is `unknown` (`unknown[]`) in TypeScript and `object` (`object[]`, `IList<object>`) in .NET, and warning `SW4002` names the type. Before #290 a collection of them was left out with `SW2030`: a warnings baseline loses that entry, and gains the `SW4002` one for an enum.
- **No automatic 400:** such a controller runs the action with an invalid model state, so its operations get no validation arm (ADR 0035), whether the object is in a form or in the query.
- **Conventional routes are not read.** An action without a route template on itself, its controller or a base class is reached only through `MapControllerRoute`, which is in the application's code. It is left out of the client, with warning `SW2031` when it has an HTTP method attribute. A template counts when it is there, also an empty one (`[HttpGet("")]`).

## Header parameters (`[FromHeader]`)

A caller passes the value of a `[FromHeader]` parameter in the call, and the client sends it as that header (ADR 0029, addendum). In .NET it is a parameter of the client method; in TypeScript it is a member of the [params object](typescript-client.md#the-parameters-of-a-method), next to the query values.

<!-- illustration: backend source with header parameters, and the signatures generated for it -->
```csharp
[HttpPost] public ActionResult<Order> Place([FromHeader(Name = "Idempotency-Key")] string key, OrderDraft draft, int copies = 1) => …;
[HttpPut("{id}")] public ActionResult<Order> Replace(int id, OrderDraft draft, [FromHeader(Name = "If-Match")] string? etag = null) => …;

// TypeScript: place(body, { key, copies? }, options?)  replace(id, body, { etag? }?, options?)
// .NET:       PlaceAsync(body, key, copies = null, ct) ReplaceAsync(id, body, etag = null, ct)
```

- **The header's name** is the explicit `Name`, else the parameter's name as it is written: `[FromHeader] string tenantId` reads the header `tenantId`, not `Tenant-Id`. The framework compares header names without regard to case.
- **Where it stands:** in TypeScript the member stands where the action has the parameter, which means nothing to a caller, who names it. In .NET a required header parameter follows the body, as the last of the required parameters; an optional one follows the optional query parameters, as the last before the cancellation token. The parameters a method has without its headers keep their order.
- **Required and optional** are what they are for a query parameter: a value without a C# default has to be passed, one with a default may be left out, unless it has `[BindRequired]` or `[Required]`. A value that is `null` or `undefined` is not sent, and neither is an empty collection.
- **The value is written as for a URL,** without the percent-encoding ([Path parameters](#path-parameters)): a number and a flag in the invariant form, a `Guid` in the `D` format, dates in the round-trip format, a `byte[]` as Base64, a type the backend parses itself as the text the caller passes. An enum is written by its member name by the .NET client and by a TypeScript client that holds it as a string; a TypeScript client that holds it as a number sends the number. Model binding reads all of these.
- **A collection** (`string[]`, `IEnumerable<int>`) is one header line with its elements separated by `, `. Model binding reads repeated header lines and one comma-separated line alike, and both `fetch` and `HttpClient` join repeated lines into one anyway. An element with a comma, with space at its ends or without any text is put in quotes, which the binder takes off again; it does not read an empty element at all, quoted or not. Without the header the action gets an empty collection.
  - **An element that is a quoted text already is sent as it is,** also with `W/` in front: `["\"a\"", "W/\"b\""]` for `[FromHeader(Name = "If-None-Match")] string[] etags` is the line `"a", W/"b"`. The binder takes the quotes off the first (`a`) and leaves the weak tag as it is.
- **Refused before the request,** with the parameter's name in the error (`RangeError` in TypeScript, `ArgumentException` in .NET):
  - a value with a character outside printable ASCII, the space and the tab: a line break and any other control character, and every character beyond ASCII. A platform refuses the first; the last `fetch` writes in an encoding the server does not read, and `HttpClient` does not send it. Encode such a text yourself (Base64, percent-encoding) and decode it in the action;
  - an element of a collection with a quote (`"`) that is not the quoting of the whole element (`a"b`): nothing escapes it, and the binder then reads the rest of the line as one element;
  - in a browser, a header the browser sets itself, below.
- **Leading and trailing space of a single value is not sent:** HTTP trims it.
- **A header the client sets itself is no parameter.** The HTTP stack of each client family writes some headers for the request it builds, and a value of the caller's would be dropped, replaced or fail the request. Such a parameter is left out of the client method with warning `SW2050`, and the action reads what the client sends anyway:
  - `typescript`, `vue`, `react` (`fetch`): `Content-Type`, `Content-Length`, `Host`, `Transfer-Encoding`, `Connection`, `Keep-Alive`, `Upgrade`, `Expect`. A browser drops a value for them; Node.js replaces `Host` and `Connection` with its own and fails the request for the others;
  - `dotnet` (`HttpClient`): `Content-Type`, `Content-Length`, `Content-Encoding`, `Content-Language`, `Content-Location`, `Content-MD5`, `Content-Range`, `Content-Disposition`, `Allow`, `Expires`, `Last-Modified`, which are headers of the body and not of the request, and `Transfer-Encoding`. `Host` is sent.
- **A name that is no header name** (`[FromHeader(Name = "bad name")]`; a name consists of letters, digits and ``!#$%&'*+-.^_`|~``) is left out with `SW2050` as well: no client can send it.
- **A header a browser sets itself, and a script elsewhere may set** (`Cookie`, `Origin`, `Referer`, `Accept-Encoding`, `Date`, `Via`, every `Sec-…` and `Proxy-…` header, and the others of the Fetch standard's forbidden request headers): a browser drops a value a page sets for it, without an error, and sends its own or none; Node.js sends the value. In `typescript`, `vue` and `react` such a parameter is optional whatever the action says, and warning `SW2051` names it. Leave it out in a browser. The method asks the platform's own `Request` whether the header stays; where it does not, a value is refused with a `RangeError`, and where it does, it is sent. The .NET client sends it.
- **Cross-origin requests from a browser:** a header that is not one of the few the browser calls safe (`Accept`, `Accept-Language`, `Content-Language`, and `Content-Type` for a form) makes the request a preflighted one. The backend's CORS policy has to allow it, or the browser refuses the call before it is sent: `policy.WithHeaders("Idempotency-Key", "Content-Type")` or `AllowAnyHeader()`. A JSON body needs that for its `Content-Type` already; a header parameter adds its header's name to the list.
- **The shipped adapter** passes the header on as it is, and it wins over a header of the same name from the adapter's `headers()`, whatever the case of the two names ([HTTP adapter](http-adapter.md)). An adapter of your own gets it in `HttpRequest.headers`.
- **Not sent, with a warning:**
  - an object under `[FromHeader]` (`[FromHeader] TraceContext trace`), a collection of objects, a dictionary, `object`: `SW2050`. Model binding reads such an object from the members that have a `[FromHeader]` of their own; read each header as a parameter instead;
  - a member with `[FromHeader]` inside a query object (`SW2007`). The binder reads it from the header, and the client method has no parameter for it. In a form's DTO such a member is sent as a form field, which the binder does not read;
  - the second of two parameters that read the same header (`SW2008`): the binder gives both the same value.
- **The validation arm:** under `[ApiController]` a `string` from a header that may not be null and has no default value is required, and gives the operation its 400 arm ([Responses](responses.md)).

## Lower-case paths (`routeOptions.lowercaseUrls`)

A [route token](#route-tokens) is replaced by a name as it is written, so `[Route("api/[controller]")]` on `OrdersController` gives `/api/Orders`. ASP.NET Core matches paths without regard to case, so that works. A backend that sets `RouteOptions.LowercaseUrls` writes its own links in lower case (`Url.Action`, `LinkGenerator`, the `Location` of `CreatedAtAction`), and ApiExplorer, which OpenAPI documents are built from, describes its paths in lower case too. The client then sends the paths in lower case as well, so that they are the ones the backend writes, in its logs and wherever a path is compared (#361).

SignWeave reads the switch from the backend's source where it is certain: a wrong `true` would change paths that are right as written, so wherever the source leaves a doubt, the paths stay as written and warning `SW2039` names the key.

<!-- illustration: the two literal forms of the switch in a backend's startup code -->
```csharp
builder.Services.AddRouting(o => o.LowercaseUrls = true);
builder.Services.Configure<RouteOptions>(o => o.LowercaseUrls = true);
```

**The rule.** The paths are lower-cased when every place that configures the default `RouteOptions` in code that is read assigns `LowercaseUrls` the constant `true`, unconditionally, and nothing that configures them is unread. In detail:

- **Places that configure them:** `AddRouting(…)`; `Configure`, `PostConfigure`, `ConfigureAll`, `PostConfigureAll` with `<RouteOptions>`; `AddOptions<RouteOptions>().Configure(…)` and `.PostConfigure(…)`; each with a lambda (expression or block body), a method group of the source, and the helpers of the source the lambda calls, one level deep. And a class of the source that implements `IConfigureOptions<RouteOptions>`, `IConfigureNamedOptions<RouteOptions>` or `IPostConfigureOptions<RouteOptions>`, where a registration of it is seen (`AddSingleton<IConfigureOptions<RouteOptions>, Setup>()`, `ConfigureOptions<Setup>()`, an instance `new Setup()` as the argument); a class nobody registers is not read.
- **Code that is read:** the top-level statements, a method or local function the source names somewhere (whether that code runs is not followed), and a method ASP.NET Core calls by convention, `ConfigureServices` or `Configure{Environment}Services` with an `IServiceCollection`. A method nobody calls is not read.
- **Named options:** routing reads the default instance. A call for another name (`Configure<RouteOptions>("other", …)`) is not read; the name `""`, `Options.DefaultName`, no name, and `ConfigureAll` count.
- **Doubtful, so `SW2039` and the paths as written:** an assignment, or a call that configures the options, under a condition (`if`, `?:`, `switch`, a loop, `try`, `?.`, `&&`, `||`, `??`, a nested lambda) or inside `#if`; a value that is no constant; constants that contradict each other, in any order or phase (a `PostConfigure` runs after every `Configure`, so the order of the calls says nothing); a delegate from elsewhere; the options bound from configuration (`Configure<RouteOptions>(builder.Configuration.GetSection("Routing"))`, `Bind`, `BindConfiguration`); the options handed to a method without source that is not ASP.NET Core's own; a registration of `IConfigureOptions<RouteOptions>` whose implementation is no class of the source (`new ConfigureNamedOptions<RouteOptions>(…)`, a factory); a name of the options that is no constant.
- **Not seen, and so neither read nor warned about:** a call in a referenced project's code (`AddServiceDefaults()` of a shared project), a helper two calls deep, a method nobody in the source calls, a class nobody registers in the source. For these, say it with the key.

The key says it, and wins over what is read, in either direction:

```yaml
routeOptions:
  lowercaseUrls: true
```

As in ASP.NET Core, it lower-cases the whole path, the written parts of a template as well as what replaces a token: `[Route("Api/V1/[controller]")]` gives `/api/v1/orders`. The names of route placeholders stay as they are, and so do the values a caller passes for them. The server's own links lower-case the values too (`/signals/abc` for an id `AbC`), so a `Location` header or a logged link may differ from the client's path in the values. To keep the paths as written in a backend that sets the switch, set `lowercaseUrls: false`.

- **`LowercaseQueryStrings` and `AppendTrailingSlash` are not modelled.** They change only the links the backend writes (measured with .NET 10: `LowercaseQueryStrings` lower-cases the query of a link, its values included, also without `LowercaseUrls`; `AppendTrailingSlash` adds a `/` before the query), and the server matches a query key without regard to case and a path with or without a trailing slash. The client sends the query keys as the parameters are named, its values as the caller passes them, and no trailing slash.
- **Hubs** connect at the path of their `MapHub` call as written; the switch does not change it.

## Query objects (`[FromQuery]` on an object)

An object an action binds from the query stays one parameter of the client method. The client sends it member by member, under the keys ASP.NET Core's model binding reads (ADR 0031).

<!-- snippet: tests/SignWeave.Docs.Tests/Backend/Notebook.cs#query-object -->
```csharp
public sealed class NoteFilter
{
    public string? Text { get; set; }
    public NoteColor? Color { get; set; }
    public List<string>? Tags { get; set; }
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 20;
}
```

<!-- snippet: tests/SignWeave.Docs.Tests/Backend/Notebook.cs#query-action -->
```csharp
[HttpGet]
public ActionResult<Page<Note>> List([FromQuery] NoteFilter filter) => notes.Find(filter);
```

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/typescript/query.ts#query -->
```ts
export async function yellowNotes(notes: NotesClient, text: string): Promise<Note[]> {
    // GET /notes?Text=…&Color=Yellow&Tags=home&Tags=urgent&PageSize=50
    const result = await notes.list({ text, color: "yellow", tags: ["home", "urgent"], pageSize: 50 });

    if (result.unexpected || result.status !== 200) throw new Error(`HTTP ${result.status}`);
    return result.body.items;
}
```

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/dotnet/QueryAndFiles.cs#query -->
```csharp
public static async Task<IReadOnlyList<Note>> YellowNotesAsync(INotebookClient client, string text)
{
    // GET notes?Text=…&Color=Yellow&Tags=home&Tags=urgent&Page=1&PageSize=50
    var filter = new NoteFilter(Text: text, Color: NoteColor.Yellow, Tags: ["home", "urgent"], PageSize: 50);

    return await client.Rest.Notes.ListAsync(filter) is NotesListResult.Ok ok
        ? ok.Value.Items
        : throw new InvalidOperationException("The notes could not be listed.");
}
```

- **Keys** are the C# property names, or the explicit name on a property (`[FromQuery(Name = …)]`, `[BindProperty(Name = …)]`, `[ModelBinder(Name = …)]`): `[FromQuery(Name = "q")] public string? Search` is sent as `q=…`. They are not the wire names: model binding does not know the JSON naming policy. You pass the object as its generated type has it, in TypeScript with the wire names.
  - On a positional record put the name on the parameter (`record R([FromQuery(Name = "q")] string? Search)`). Model binding creates the record through its constructor and does not look at `[property: FromQuery(…)]`, and neither does the client.
- **Values** are written in the form model binding reads: an enum by its C# member name (see [Path parameters](#path-parameters) for an enum with a type converter of its own), numbers and dates invariantly. A member that is `null` or `undefined` is left out. A collection of values is a repeated key. A nested object is dot notation: a member `Sort` with a property `Field` is sent as `Sort.Field=name`.
  - **A `byte[]` member** is one Base64 value. In TypeScript the member is a `string` that holds the Base64 text, and it is sent as it is; in .NET it is a `byte[]`.
  - **An empty collection is no key** (#275): a query and a form have no representation for one. Where the server accepts a request without the key, an empty collection is simply not sent: a member with an initializer (`List<int> Ids { get; init; } = []`, also with `[Required]` or the `required` modifier) keeps it, a nullable one and one without nullable annotations is `null`, and a collection parameter (`[FromQuery] int[] ids`) is empty. **A member that may not be null and has no initializer** (`List<int> Ids { get; init; }`, also `= default!`), one with `[Required]` and no initializer, and one with `[BindRequired]` are refused by the server without their key (where nothing in the type's source can have set the member: a constructor that sets it, also a base's, or a getter of its own gives it a value; a collection parameter only with `[BindRequired]`), so the client refuses an empty one before the request, as it refuses an empty path value: a `RangeError` in TypeScript (`The collection 'Ids' must not be empty: …`), an `ArgumentException` that names the parameter in .NET. The same holds for such a member of a form. Give it an initializer, or make it nullable, where "none" is a value a caller sends. See the [binding table](request-and-response-shapes.md#what-a-missing-key-gets).
- **Prefix:** keys have no prefix, unless the query would be read wrongly without one. Then every key of the object gets the parameter's name in front (`filter.Page=2`):
  - the parameter has an explicit name (`[FromQuery(Name = "f")]` gives `f.Page=2`);
  - another query object or a plain query parameter of the action has the same key;
  - a key is the parameter's name or sits under it, for example a member `Term` of a parameter `term`. A key that only starts with the name does not count: `TermMode` is no key under `term`.
  - An empty explicit name (`[FromQuery(Name = "")]`) means no prefix. Model binding then reads the members without one and does not fall back to the parameter's name. Before #294 the client sent such an object as `term.Term=…`, and nothing arrived.
  - A form DTO follows the same rule, with two more cases without a prefix: a type with a model binder of its own, and a DTO whose only key is the parameter's name ([Files and forms](files.md)).
- **Not sent:** a value in a property without a public setter, and a property with `[BindNever]` or `[JsonIgnore]`. The binder does not read them. The type you pass has only the second: a property the server never reads is not part of a type that is sent (see [Request and response shapes](request-and-response-shapes.md#request-and-response-shapes)).
- **Left out with warning `SW2007`:**
  - a collection of objects, a dictionary of objects, an `IReadOnlyDictionary`, a member whose type is that of an object it sits in (`Node? Next` in a class `Node`, whose other members are sent) and a type without a known text: a flat query cannot carry them. A dictionary of values is sent ([Dictionaries](#dictionaries-in-a-query-or-a-form)). A dictionary left out is not part of the type you pass either, where the type is only a query object;
  - a struct, also a record struct or a nullable one: model binding sets the members of a copy, which is lost, so it never binds one, whatever is sent (#276). Such a member is not part of the type you pass either, where the type is only a query object. A struct that parses itself (`IParsable<T>`, a type converter) is different: it is read from one text, and is sent as that text (below). As the `[FromQuery]` parameter itself a struct makes the action fail, so use a class or a record class;
  - an object model binding cannot create: a record with several constructors that have parameters, or a class that is no record without a constructor without parameters. As the parameter itself it makes the action fail;
  - a member with a binding source of its own (`[FromHeader]`, `[FromRoute]`, `[FromBody]`, `[FromForm]`, `[FromServices]`): the server does not read it from the query.
- **A member whose type parses itself** (`TryParse`, `IParsable<T>`, a type converter on a class, a record or a struct of the backend) is read by model binding from one text under its key, never member by member (`S=1-2`; `S.From=1` is ignored). The client sends it as that text (#315), also inside a nested object and in a form. You pass the text the backend's code parses:
  - where the type you pass is only a query object or a form object, the member is an optional `string` in it: `S?: string` in TypeScript, an init property `string? S { get; init; }` in .NET. A record keeps the parameters it had, in their order, so a call written for an earlier version still compiles; in a form's record a new member comes last;
  - where the server demands the key (`[BindRequired]`, `[Required]`, a reference that is not nullable and has no initializer), the member is required, as any demanded member is: the server answers 400 without it;
  - a list or an array of such a type is sent as repeated keys (`S=1-2&S=3-4`, a `string[]`), a dictionary as numbered pairs with its keys and values as text. A member without a setter is not sent: model binding does not set it;
  - where the same type is a JSON body as well, its member keeps the parsed type, which the JSON body needs. In TypeScript the query parameter's type has a `string` in its place. The .NET client has one record for both, which cannot hold the text, so it leaves the member out with `SW2007` (`SW2005` in a form). The same holds in .NET where the type is a response as well;
  - before #315 the member was left out with `SW2007`, whose advice asked for a change of the backend.
- **What is left out is no part of the type you pass** (#294), where the type is only a query object or an object inside one, and no other query object or form sends that member. Before, such a member stayed in the type, sometimes as required, and the client did not send it. A member that one operation leaves out and another sends stays in the type; each operation sends what it can.
- **A nested object with `= new()`** is required where its type has a member the server demands (`[Required]`, or a reference that may not be null and has no initializer), at any depth, also where its type admits null. The server refuses a request without a key for that member, even though the object has an initializer (#294). That holds where the type is a JSON body as well. In a type that is only a JSON body, or that a hub uses, the member stays optional in TypeScript, and in .NET where its type admits null. Give it a value there as well: the server also refuses a JSON body without it.
- **Only an explicit `[FromQuery]`** makes an object a query object under `[ApiController]`. On a controller without it, an object that names no source is one as well ([Where a parameter is read from](#where-a-parameter-is-read-from)).

## Dictionaries in a query or a form

A dictionary is sent the way ASP.NET Core's model binding reads it (#290): one numbered pair of keys per entry. This holds for a `[FromQuery]` parameter, a member of a query object, a `[FromForm]` parameter and a member of a form DTO, in every client.

| The dictionary | Sent as |
|---|---|
| `{ "a]b": "1", "x": "2" }` for `[FromQuery] Dictionary<string, string> map` | `map[0].Key=a]b&map[0].Value=1&map[1].Key=x&map[1].Value=2` (percent-encoded) |
| an empty one | `map=` |
| `{ Red: [1, 2] }` for `Dictionary<Color, List<int>>` | `map[0].Key=Red&map[0].Value=1&map[0].Value=2` |
| a member `Tags` of a query object | `Tags[0].Key=…&Tags[0].Value=…`, behind the object's prefix where it has one |
| a form field | the same keys, as form fields |

- **Why numbered pairs:** model binding also reads `map[key]=value`, but that form loses every key with a `]` in it (`map[a]b]=1` arrives as the key `a`). The numbered form carries any key: `]`, `[`, `.`, `=`, `&`, spaces and letters beyond ASCII. The `DictionaryBindingTests` of the .NET generator's tests ask a hosted backend for each form.
- **Keys and values** are written as any query value: an enum by its C# member name, numbers and dates in the invariant form. A value that is `null` is sent empty, and arrives as `null`. A value that is a collection repeats its `Value` key.
- **An empty dictionary is `map=`,** which model binding reads as an empty one. That works for a member too, also one the server refuses without its key (`Tags=`). Without any key for it, model binding fills a dictionary *parameter* with all the other keys of the query or the form (`?z=7` gives the action `{ "z": "7" }`). So a dictionary parameter that is `null` is sent as an empty one too: the action never gets `null` there anyway. A member that is `null` is not sent, and the action gets `null` or the member's initializer. The same holds without `[ApiController]`, where a dictionary that names no source is read from the query.
- **Refused before the request,** with a `RangeError` in TypeScript and an `ArgumentException` in .NET:
  - an empty dictionary parameter with `[BindRequired]`, in the query and in a form: the action refuses even `map=`. A member with `[BindRequired]` is not refused, since the action accepts `Tags=`;
  - an entry whose value is an empty collection, which has no representation;
  - an empty key: `map[0].Key=` makes the action fail with an exception (500).
- **Keys that are one key on the server** make the action fail (500): in TypeScript a key is a string, so `{ red: …, Red: … }` for an enum, `"1"` and `"01"` for a number, or a `Guid` in upper and lower case give the server the same key twice. The client does not check this.
- **Types:** `Dictionary<K, V>`, `IDictionary<K, V>`, `SortedDictionary<K, V>` and a class derived from one of them, as a parameter or a form field; in the client the last two are a plain dictionary of their keys and values. A member of a query object has to be `Dictionary<K, V>` or `IDictionary<K, V>`. The keys are values (a string, a number, a `Guid`, an enum, a date, an enum of the framework such as `DayOfWeek`); the values are values or collections of values.
- **Left out, with `SW2007` in a query and `SW2005` in a form:**
  - a member of a query object, or of an object in a form, that is a dictionary whose values are of a collection class (`Dictionary<string, Tags>` with `class Tags : List<string>`, #469). Declare the values as `List<T>` or `T[]`. As a parameter it is sent;
  - a member of a query object, or of an object in a form, that is or holds a collection class that parses itself (`class StatusList : List<string>, IParsable<StatusList>`, #472). The client's type has the collection there, and not the text. A parameter of that class is sent as its text;
  - a dictionary whose values are objects or dictionaries. Model binding reads such values from keys like `map[0].Value.X`, which the client does not write;
  - an `IReadOnlyDictionary<K, V>`. Model binding never creates one: as a parameter it makes the action fail, as a member it stays `null`. Declare it as `Dictionary<K, V>` or `IDictionary<K, V>`;
  - a member of a query object whose type is a `SortedDictionary<K, V>` or a class derived from a dictionary. Declare it as `Dictionary<K, V>` or `IDictionary<K, V>`;
  - any other type a query or a form can't carry: `object`, `dynamic`, `JsonElement`, a collection of objects or of collections, a `KeyValuePair<,>`, a tuple, an interface, a framework class that is not read from one text (`MailAddress`, `StringBuilder`), a record that the configuration excludes. Before #290 such a parameter was sent as its `String()` or `ToString()` (`[object Object]`), which the server could not read.
- **Still sent as their text, as before:** a type the model has no definition for, such as an enum of the framework (`DayOfWeek`, `HttpStatusCode?`), also in a collection and as a key or value of a dictionary. Model binding reads it from that text, and the caller passes it.
- **Framework types in a query object or a form** (#302) follow the same rule as a single parameter. This covers a member of a query object, a field of a form or a form DTO, and an element of a form collection. A framework enum (`DayOfWeek`, `HttpStatusCode`) is `unknown` in TypeScript and `object` in .NET, with warning `SW4002`. A framework type model binding reads from one text (`char`, `IPAddress`, `Version`, `CultureInfo`) is a `string` as a field of a form, and the any-type with `SW4002` in the generated type of a query object or of an object inside a form. A `Uri` is a `string` in TypeScript and a `Uri` in .NET, in both places. Either way the client sends the text the caller passes. Before #302 the client named the framework type, which it never generates (TS2305, CS0246), left such a query-object member out with `SW2007`, or split a `[FromForm] IPAddress` into fields of its members, which the server does not read. A type with no converter and no `TryParse` (`TimeZoneInfo`) binds from no text, also not in these positions.
- **A class derived from a collection** (`Tags : List<string>`, #302) is read by model binding as the collection it derives from. Its own members (`Extra`) are never read.
  - As a query parameter, a form field or a member of a form DTO it is a list of its elements in the client, sent as repeated keys: `tags=a&tags=b`.
  - As a member of a query object it is left out with `SW2007`, as a class derived from a dictionary is. Declare it as `List<T>` or `T[]` to have it sent. Where the type is a JSON body as well, the type you pass still has the member, as a list (`string[]`), but the query does not send it.
  - Left out as well: a class model binding cannot create or fill. That is one without a public constructor without parameters (the request fails) or one derived from `ReadOnlyCollection<T>` (it keeps its own items).
  - Before #302 such a parameter made the generator crash, or was sent as an object of its own members.
- **A type the backend parses from one text itself** (`TryParse`, `IParsable<T>`, a type converter) is a `string` in the client, also as the element of a collection (sent as repeated keys) and as the key or value of a dictionary, in the query and in a form, and as a member of a query object or a form object, alone, in a collection or in a dictionary ([above](#query-objects-fromquery-on-an-object), #315). A class derived from a collection that parses itself is left out as such a member (#472, [above](#dictionaries-in-a-query-or-a-form)).
- **A query parameter that a model binder of its own reads** (`[ModelBinder(typeof(MyBinder))]` on the parameter or its type) gets warning `SW2023`, because only the binder knows which keys and which text it reads:
  - with an explicit `[FromQuery]` the client sends what the default binder would read, as before: one value, or an object member by member. A binder that reads the members (`r.X`, `r.Y`) gets them; one that reads one text under the parameter's name does not;
  - without a source attribute the parameter is a `string`, sent under its name. A binder that reads that text gets it; one that reads members does not. Before #290 the object was sent as its `String()` or `ToString()`, which no binder reads.
