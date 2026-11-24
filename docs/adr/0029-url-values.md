# ADR 0029: A value is written into a URL in one way, the way model binding reads it

Date: 2026-10-10
Status: Accepted

## Context

The .NET REST emitter formatted a value for the URL in three places: for a path segment, for a query value and for an element of a query collection. Each had its own rule per type, and each got some types wrong (#32, #159):

- **Did not compile:** a `Guid` in the query (`ToString(IFormatProvider)` does not exist), a required enum or any other value type in the path or the query (`?.` on a value type), and `Uri`, `TimeSpan`, `byte[]` and `object` parameters.
- **Compiled, but lost information:** `DateTime` and `DateTimeOffset` were written in the invariant culture's general format, without fractions of a second, and a `DateTime` without its UTC marker. A `TimeOnly` lost its seconds.
- **One per place:** the same defect was repaired for collections (#28) while the single-value paths kept it.

ASP.NET Core reads route and query values with model binding, not with the JSON options. What a client writes has to be what the binder for the parameter's type parses.

## Decision

1. **One table.** `UrlValue` gives the text of a value. A path segment, a query value and an element of a query collection all use it, and percent-encode the text afterwards.

   | Type | Text |
   |---|---|
   | `string` | as it is |
   | `bool`, numbers | `ToString(InvariantCulture)` |
   | `Guid` | `ToString()`, the `D` format |
   | enum | the member name |
   | `DateTime`, `DateTimeOffset` | round-trip format `O` |
   | `DateOnly` | `yyyy-MM-dd` |
   | `TimeOnly` | `hh:mm:ss[.fffffff]`, the time of day as a `TimeSpan` in format `c` |
   | `TimeSpan` | constant format `c` |
   | `Uri` | `OriginalString` |
   | `byte[]` | Base64, as one value |
   | anything else | `Convert.ToString(value, InvariantCulture)` |

2. **An enum is written by its member name,** not by its number and not by its JSON wire name.
   - Model binding reads the member name, ignoring case, and the number. It does not know the JSON naming policy or `[JsonStringEnumMemberName]`.
   - A name passes a route constraint such as `:alpha` and reads better in a log than a number.
   - Query collections already sent the name, and the generated enum keeps the server's member names.
   - A value without a member name is written as its number, which binding reads too. That is the case for a combination of flags: the generated enum has no `[Flags]`.
   - **Behind a route constraint it is written in the form that passes** (#163). `status/{status:int}` does not match `status/Open`, and `status/{status:alpha}` does not match `status/1`; either way the request is answered with 404.
     - `RouteConstraints` evaluates the placeholder's inline constraints at generation time, for the numbers and for the names of the enum at hand, as the framework evaluates them: `int`, `long`, `decimal`, `double`, `float`, `bool`, `guid`, `datetime`, `min`, `max`, `range`, `alpha`, `minlength`, `maxlength`, `length`, `required`, and `regex`, whose pattern is matched without regard to case.
     - Every number passes and some name does not: the number is written (`{s:int}`, `{s:maxlength(1)}`, `{s:regex(^[[0-9]]+$)}`). Every name passes and some number does not: the name (`{s:alpha}`, `{s:minlength(2)}`, `{s:regex(^[[A-Z]])}`).
     - Where the constraints do not decide, the default stays: both forms pass, neither does, or it differs from member to member. A constraint the application registers itself is not known and counts as passed, and so does a `regex` whose pattern .NET cannot compile or match within a second.
     - A value without a member (a combination of flags, a number of a newer server) is written as its number whatever the route asks for.
3. **A `byte[]` is one value.** The model describes it as an array of bytes (since #171 it does not: a `byte[]` is `PrimitiveKind.Bytes`, see the note at the end), but model binding reads it from one Base64 string. Every other collection is one `name=value` pair per element.
4. **Every expression compiles on every target framework.** On netstandard2.0 `DateOnly` and `TimeOnly` are aliases of `DateTime` and `TimeSpan` (ADR 0005), so a `TimeOnly` is formatted through its ticks, which both types have. A `TimeSpan` that is not a time of day (negative, or a day and more) keeps its text, and the server refuses it.
5. **The last row compiles for every type.** A type the table does not know is written as well as `Convert.ToString` can; it never breaks the build of the client.
6. **A value is written under the name model binding reads it under** (#209, added later). An attribute can give a parameter another name than its own: `[FromQuery(Name = "q")] string term`, `[FromRoute(Name = "id")] int orderId`, `[ModelBinder(Name = …)]`.
   - Both client families sent a query value under the parameter's C# name (`?term=…`), which the binder does not read, and left a placeholder `{id}` in the path as written, because no parameter had its name.
   - The IR keeps both names: `RestParameter.Name` is the parameter's name in the client method, `RestParameter.BinderName` the explicit name, or null when there is none. A client sends a query value under `BinderName ?? Name` and fills the placeholder of that name.
   - **Where the value is read from** follows the framework, which `QueryObjectBindingTests` asks for every case. With `[FromRoute]` or `[FromQuery]` it is the route or the query. Without one of them, as with `[ModelBinder(Name = …)]` or no attribute at all, the controller decides:

     | Controller | Is a route placeholder | Source | Key |
     |---|---|---|---|
     | `[ApiController]` | the parameter's own name | route | the explicit name, else the own |
     | `[ApiController]` | not the own name | query | the explicit name, else the own |
     | plain | the explicit name, else the own | route | that name |
     | plain | neither | query | the explicit name, else the own |

     `[ApiController]` infers the source from the parameter's own name and then reads under the explicit one. So `[HttpGet("a/{id}")] A([ModelBinder(Name = "id")] int orderId)` reads `?id=`, not the route, and `[HttpGet("b/{id}")] B([ModelBinder(Name = "x")] int id)` reads a route value `x`, which does not exist. A plain controller has no source: it looks the name up in the route and then in the query.
   - **A placeholder is never sent as written where a parameter has a value for it.** A placeholder no path parameter fills takes the value of a plain query parameter that has its name or its key (`RestParameter.FillsPlaceholder`), besides the query: action `A` above is requested as `a/7?id=7`. The server needs something in that segment to match the route and reads the value from the query.
   - **A value that cannot reach the action is reported** with warning `SW2008`.
     - A route value under a name no placeholder has (`B` above under `[ApiController]`) is never bound. The parameter still fills the placeholder of its own name when nothing else does, because the route needs the segment; otherwise it is no parameter of the client method.
     - Of two parameters that read one query key or one route value, model binding gives both the first value. The first is sent and the other is no parameter of the client method. Two entries with one key would also be a query object literal TypeScript refuses.
   - **A key is escaped wherever it is written into source:** as a string literal in TypeScript and in C#, percent-encoded in the .NET client's query. An attribute can name any text (`[FromQuery(Name = "a\"b")]`).
   - `[FromHeader(Name = …)]` is read into the model in the same way. It changes nothing a client sends: a header parameter is not a parameter of the generated method.

## Consequences

- **The client compiles for every parameter type.** A test generates one operation for every kind of value in every position and with every nullability, and builds the client for netstandard2.0 and net10.0.
- **The texts are checked against a server.** A test hosts a controller, generates a client from its source and compares the value each action binds with the value that was passed.
- **Changed on the wire:**
  - `DateTime` and `DateTimeOffset` in a path or a query carry every tick and the `Z` or the offset, e.g. `2026-10-10T12:30:15.1234567Z`. A local `DateTime` carries its offset, and the server reads the same instant as UTC.
  - A `DateOnly` is `2026-10-10` instead of `10/10/2026`, which as a path value matched no route because of its `/`.
  - A `TimeOnly` keeps its seconds and fractions.
  - A `byte[]` query parameter is one Base64 value instead of one pair per byte.
- **Form fields are not part of this.** `FormValues` writes an enum by its number, which form binding reads as well.
- **The TypeScript clients follow for enums** (#163). They sent an enum by its JSON wire name, which model binding does not read once the name differs from the member name by more than case.
  - **A string enum,** which TypeScript holds by its wire name, is sent by its member name. `rest-client.ts` has a lookup from wire name to member name for each such enum it writes into a path, a query or a form. A value without an entry is sent as it is: a member whose wire name is its name. Behind constraints only the numbers pass, a second lookup gives the member's number.
  - **An integer enum,** which TypeScript holds by its number, is sent as that number wherever the route does not ask for the name: in a query, in a form, and in a path without a constraint that decides. The number is what model binding reads in every case: for a combination of flags, for a number without a member (a newer server), and for a member whose name another member has in another case, where a name is read as the first of the two. The .NET client sends the name of such an enum there, so the two families send different texts for the same value; both are read as that value, except for members that differ only by case.
  - **Behind constraints only the names pass** (`{colour:alpha}`) an integer enum is sent by its member name from TypeScript as well, through a lookup from number to name. So behind a constraint that decides, both families send the same text.
  - A form field is written this way too. The .NET client still writes an enum in a form by its number, which form binding reads as well.
- **A Base64 value or a URI with a `/` cannot be a plain path segment:** ASP.NET Core does not decode `%2F` in a route value (ADR 0028).

## Addendum: bytes are one kind in the model, and Base64 text in TypeScript (#171)

- **The model has a `byte[]` as `PrimitiveKind.Bytes`,** not as an array of bytes, and `ReadOnlyMemory<byte>` and `Memory<byte>` with it. `BytesPremiseTests` asks the real serializer and the real model binder:
  - System.Text.Json writes and reads all three as one Base64 string and refuses an array of numbers for them; `List<byte>`, `IEnumerable<byte>` and `byte?[]` are arrays of numbers and stay collections in the model.
  - Model binding reads a `byte[]` from one Base64 value in a path, a query and a form, and refuses a value per byte with 400. It has no binder for the two memory types: an action with such a parameter fails whatever is sent, so nothing a client sends for one is right. The new warning `SW2020` says so for a parameter; as a member of a query object such a type is left out with `SW2007`.
- **The TypeScript family holds bytes as the Base64 text:** `string` in a type, a body, a response, a hub argument and a parameter, with a doc comment on a field. That one text is what every position needs: the JSON string and the URL value. It is written into a URL as it is.
  - The plain `byte[]` path or query parameter, which went out as one value per byte, is right with that; so is a form field, which was one part per byte.
  - The conversion of a `number[]` query member (`__base64`, ADR 0031 decision 5) is gone: nothing holds a `number[]` any more, and a caller-side conversion would only be needed for a type the client no longer has.
- **The .NET client holds a `byte[]`** everywhere, which its serializer writes as Base64, and writes it into a URL and now into a form (`FormValues`) as Base64. A form field of bytes was one part per byte there too, in code that did not compile.
- **A form field of bytes is a value, not a collection:** it is required where a value would be.
- **Still true:** a Base64 text with a `/` is no path value (ADR 0028).
