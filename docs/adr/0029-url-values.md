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
   - `[FromHeader(Name = …)]` is read into the model in the same way. It changes nothing a client sends: a header parameter is not a parameter of the generated method. *(Superseded by #240, see the last addendum: a header parameter is one, and is sent under that name.)*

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

## Addendum (2026-11-25): a header parameter is a parameter of the client method (#240)

A `[FromHeader]` parameter was in the model (`RestParameterLocation.Header`) and in no generated method. For `Place([FromHeader(Name = "Idempotency-Key")] string key, OrderDraft draft)` the clients had `place(draft)`, so a header the action requires could not be sent, and since ADR 0035 such an operation had a 400 arm no caller could avoid.

### What the framework showed

`HeaderBindingTests` hosts a backend with one action per case and sends each the headers by hand.

| The parameter | What the binder reads |
|---|---|
| any | the header named by `Name`, else by the parameter's name as written (`tenantId`, not `Tenant-Id`); names are compared without case |
| `string` | the whole line: a comma and a quote are text. Repeated lines are joined with a comma. Missing, or empty: refused under `[ApiController]` when the parameter may not be null and has no default |
| a number, `bool`, `Guid`, `DateTime`, `DateTimeOffset`, `DateOnly` | the text a query value has (decision 1): invariant numbers, `true` in any case, the `D` format, the round-trip format, `yyyy-MM-dd`. Another text, or two lines, is refused with 400 |
| an enum | the member name in any case, and the number |
| `byte[]` | one Base64 value |
| a type the backend parses (`TryParse`, `IParsable<T>`, a type converter) | the text, handed to that code |
| nullable, or with a default value, and no header | `null`, or the default. A number without a default keeps `0`. `[BindRequired]` refuses a missing header whatever the default |
| a collection of values (`string[]`, `IEnumerable<int>`, `List<TEnum>`) | repeated header lines and one comma-separated line alike, also mixed. Space after a comma is dropped. A quoted element keeps its comma and its outer space, and loses the quotes. An empty element is not read, quoted or not. A quote inside an element is not escaped by anything: the rest of the line becomes one element. No header: an empty collection |
| an object (`[FromHeader] Trace trace`) | nothing for a member without an attribute, under any name; a member with a `[FromHeader]` of its own from that header (its `Name`, else the property's name). ApiExplorer lists the object as one header parameter |
| a member with `[FromHeader]` in a `[FromQuery]` object or a `[FromForm]` DTO | the header, not the query key or the form field |

A controller without `[ApiController]` binds the same and answers nothing automatically.

What the clients' HTTP stacks do, measured against a server on a socket (`HeaderOnTheWireTests` for `HttpClient` and Kestrel; Node.js 26 by hand for `fetch`):

- Both write several values of one header as one line joined with `, `.
- `fetch` refuses a value with a line break or NUL, or with a character beyond U+00FF, with a `TypeError`, and trims the value. `HttpClient` fails the request for a character beyond ASCII.
- A browser drops a forbidden request header of the Fetch standard without an error. Node.js sends most of them as given (`Cookie`, `Origin`, `Referer`, `Date`, `Via`, `Sec-…`, `Proxy-…`), replaces `Host` and `Connection` with its own, and fails the request for `Content-Length`, `Transfer-Encoding`, `Keep-Alive`, `Upgrade` and `Expect`.
- `HttpClient` does not take a content header on a request (`TryAddWithoutValidation` returns false for `Content-Type`, `Content-Length`, `Content-Encoding`, `Content-Language`, `Content-Location`, `Content-MD5`, `Content-Range`, `Content-Disposition`, `Allow`, `Expires`, `Last-Modified`), nor a name that is none. It sends `Host`, `Cookie`, `Origin`, `Connection` and the rest as set; a `Transfer-Encoding` of the caller's is refused by the server. A header of the request wins over a default header of the client.
- A collection with entity tags: `"a", W/"b"` is read as two elements, `a` (the quotes of a plain quoted element are taken off) and `W/"b"`.

### Decision

1. **A header parameter is a parameter of the generated method in both client families,** typed like a query parameter of the same type, and is sent as the header `BinderName ?? Name`. The IR is unchanged: `RestParameter` with `Location = Header` was there, and now every target emits it. Its type is referenced like any parameter's, so it is no longer pruned.
2. **Required and optional follow the parameter's C# default,** as for a query parameter: without a default it has to be passed. A value that is null (or `undefined`) is not sent, and neither is an empty collection.
3. **The text is the table of decision 1,** without percent-encoding, through the same code as a query value (`UrlValue` in .NET, the enum lookups in TypeScript). The two families differ for an enum as they do in a query: the member name from .NET, and from TypeScript the member name for an enum it holds as a string and the number for one it holds as a number.
4. **A collection is one line, its elements joined with `, `.** That is what both platforms would make of repeated lines, and it fits `HttpRequest.headers`, a `Record<string, string>`, without changing the adapter contract. An element with a comma, with space at its ends or without text is quoted. An element that is a quoted text already, also behind `W/`, is sent as it is: that is how entity tags are written, and the line is split around it as intended. Any other quote in an element is refused before the request: it would change where the binder splits the line, and nothing escapes it.
5. **In the signature a header parameter follows the parameters that were there.** A required one is the last of the required parameters, behind the body; an optional one the last of the optional parameters, behind the optional query parameters and before the options or the cancellation token. So `place(draft)` becomes `place(draft, key)`: no existing argument moves, except optional ones behind a new required header (`list(page?)` becomes `list(tenant, page?)`), which the rule "required before optional" does not let stay.
   - *(Changed by #413, see ADR 0044: in the TypeScript family a header value is a member of the method's params object, together with the query values, and no parameter of its own. The .NET client keeps the order described here.)*
6. **TypeScript: the header goes through `HttpRequest.headers`** of the adapter contract (ADR 0034), behind the `Content-Type` of a JSON body. The shipped adapter passes it on, and it wins over a header of the same name from the adapter's `headers()`.
7. **What would not arrive as it is, is refused before the request, with the parameter's name** (as ADR 0030 does for a path value): a `RangeError` from `requestHeader` of the runtime, an `ArgumentException` from the client class's `AddHeader`.
   - A character outside printable ASCII, the space and the tab. The platforms refuse a line break; a character beyond ASCII would be sent as Latin-1 by `fetch`, which a server that reads headers as UTF-8 does not read back. One rule for both families is easier to know than the platforms' three.
   - A header the platform refuses or drops. TypeScript: the method builds the platform's own `Request` with the header and looks whether it is there. That is exact where a list of names would not be: a browser drops `Cookie`, Node.js sends it. Without a `Request` (an older runtime) nothing is known and the header is passed on. .NET: `TryAddWithoutValidation` says no; with decision 8a that is a guard no generated parameter reaches.
8. **A header a browser sets itself, and a script elsewhere may set, is optional in the TypeScript family,** whatever the action says, with the new warning `SW2051`. The names are the forbidden request headers of the Fetch standard, without those of decision 8a. A required `[FromHeader] string origin` would otherwise be a method no page can call: with a value it is refused (decision 7), without one it does not compile. Left out, the browser's own header is what the action reads. The IR has it as `IsRequired = false` for those targets, as the extraction is per target already (ADR 0028, `SW2013`); the .NET client keeps the action's flag and sends the header.
   8a. **A header the client's HTTP stack writes itself is no parameter,** and neither is one whose name is no header name (a token of RFC 9110). Both are left out with `SW2050`. A method with such a parameter could only fail (`Content-Type` in .NET: the helper always threw), send another content type than its body has (TypeScript: the parameter replaced `application/json`), or pass a value nobody receives (`Host` in Node.js is replaced). The lists are per family, as measured above: for `fetch` `Content-Type`, `Content-Length`, `Host`, `Transfer-Encoding`, `Connection`, `Keep-Alive`, `Upgrade`, `Expect`; for `HttpClient` the content headers and `Transfer-Encoding`. The action still reads the header: the one the client sends.
9. **An object under `[FromHeader]` is left out, with the new warning `SW2050`,** and so are a collection of objects, a dictionary and `object`. Sending an object's members that name a header would need a second kind of object parameter; reading each header as a parameter says the same in the backend.
10. **A member with `[FromHeader]` in a query object stays as ADR 0031 has it:** left out with `SW2007`. It does not become sendable here: the object is one parameter of the method and `RestQueryMember` has no place a value goes but the query. A member of a form's DTO is still sent as a form field the binder does not read; that is not changed either.
11. **Two parameters for one header:** the binder gives both the same value, so the first is sent and the second is no parameter, with `SW2008`, like two parameters for one query key (decision 6).

### Consequences

- **Breaking for operations with a `[FromHeader]` parameter:** their methods gain a parameter, and a required one has to be passed. The requests of other operations are unchanged; `runtime/http-adapter.ts` gains `requestHeader`.
- **The validation arm of ADR 0035 now has a parameter behind it** where its trigger is a required text of a header.
- **A `.NET` method with a header parameter on `GET` or `DELETE`** builds an `HttpRequestMessage`, where it called `GetAsync` or `DeleteAsync`; methods without one are generated as before.
- **`SW2050` and `SW2051` are new** and can fail a run with `--warnings-as-errors` or a baseline.
- **A custom header makes a cross-origin browser request preflighted:** the backend's CORS policy has to allow the header (`Access-Control-Allow-Headers`). That is the backend's to set; the reference page says so.
- **Not covered:** `[FromHeader]` on a property of a controller (`SW2022`, ADR 0035); cookies, which no attribute of MVC binds; a text beyond ASCII, which the caller has to encode (what Kestrel makes of a Latin-1 value from `fetch` was not measured; `HttpClient` does not send one).
- **Tested against a hosted backend:** `HeaderBindingTests` for the binder, `HeaderOnTheWireTests` for `HttpClient` over a socket, `HeaderParameterRoundTripTests` in both generator test projects (the TypeScript one records behind the shipped adapter from a real `Request`), `ModelValidationRoundTripTests` for the arm.

## Addendum (2026-12-04): `[EnumMember]` and enums with a type converter of their own (#311)

#311 reported that the TypeScript family sends an `[EnumMember]` value in a form or a query, which MVC refuses with 400. Measured against a hosted backend (`EnumBindingTests`, `EnumBindingRoundTripTests`), that does not happen:

| What was measured | Result |
|---|---|
| JSON of `[EnumMember(Value = "lo")] Low` under a `JsonStringEnumConverter` with a kebab-case policy | `"low"`: System.Text.Json ignores `[EnumMember]` |
| Model binding of `Low`, `low`, `1` | all three read |
| Model binding of `lo`, `x-fast` (`[JsonStringEnumMemberName]`), `next-day` (policy) | 400 |
| TypeScript client, every place model binding reads: path, query, header, query object and object inside it, collection, dictionary key and value, form field, form DTO, object inside a form | the C# member name, which arrives |
| `.NET` client at the same places | the member name, and the number in a form, which arrives |
| An enum with `[TypeConverter(typeof(ShadeConverter))]` that reads `L` and `D` | `Dark` and `1` are 400, `D` reads |
| `enum Cs { Mode = 0, mode = 1, MODE = 2 }`: model binding of `mode` and `MODE` (`CaseNameEnumTests`) | both read as `Mode`: the name is matched without regard to case, and the first member wins. `1` and `2` read right |
| The same enum before this addendum | TypeScript sent `mode` and the server got `Mode`; .NET sent `mode` in a path, a query and a header, with the same result, and the number in a form, which arrived |
| The same enum under `JsonStringEnumConverter(JsonNamingPolicy.CamelCase)` or kebab-case | every member has the JSON name `mode`: no client and not the server can tell them apart in JSON |

1. **Nothing changes for `[EnumMember]`.** The wire name a client holds is never that text, and the lookup of this ADR already turns the wire name into the member name at every place. The reference docs said otherwise since #294; they are corrected.
2. **An enum with a `[TypeConverter]` of its own gets `SW2026`** wherever model binding reads it. Only the converter knows which text it reads, so the clients keep sending what they send for any enum. The framework's own `EnumConverter` gets no warning: it reads what the default conversion reads. A converter added at run time (`TypeDescriptor.AddAttributes`) is not visible in the source.
3. **An enum whose member names differ only in case is sent by its number** at every place model binding reads it, in both families: a path, a query, a header, a form, inside objects, in collections, and as a dictionary key or value. The caller's type stays the enum. In a path whose constraints only a name passes (`{v:alpha}`) the name stays; no text there reaches the right member. For a `[Flags]` combination of names, TypeScript sends the numbers combined into one. Every other enum's output is unchanged, byte for byte.
4. **Members with one JSON name get `SW4009`**: names that differ only in case under a policy that changes case, or one `[JsonStringEnumMemberName]` for two members. Only renaming helps there, so the warning says so. The TypeScript family holds the shared name and sends the first of those members.
5. Decided by me: the number, not a different spelling. Any spelling of such a name is read as the first member, so the number is the only text that reaches the others.
