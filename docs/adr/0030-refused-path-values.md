# ADR 0030: A path value that can never be a route value is refused

Date: 2026-10-10
Status: Accepted

## Context

Path values are percent-encoded (#152), so `../../me` is sent as one segment. A value that is exactly `.` or `..` has nothing to encode, and the URL parser resolves it as a dot segment. An empty value leaves an empty segment. Either way the request reaches another route than the one that was called (#160):

| Call, for `/api/things/{id}` | Requested path |
|---|---|
| `get("..")` | `/api/` |
| `delete(".")` | `/api/things/` |
| `delete("")` | `/api/things/` |

- **Both client families behave this way:** `new URL(…)`, which `fetch` uses, and .NET's `Uri`, which `HttpClient` uses.
- **Encoding the dots does not help:** `%2e` counts as a dot.
- **The value often comes from outside,** for example from a URL the user can edit.
- **The server resolves dot segments too,** and a segment the route needs is never empty. So no action ever receives `.`, `..` or nothing as the value of a whole segment, and a client that refuses it takes nothing away.

Two more values leave the route in the same way:

- **No value for a segment that is not the end of the path.** A segment the caller may pass no value for is left out (ADR 0028). ASP.NET Core matches a missing optional or default-valued segment only at the end of the path: `mid/tail` is another route than `mid/{x?}/tail`.
- **A leading `/` in a catch-all value that starts the path.** For `{**rest}` without a prefix the value is the whole path. `/x` is then resolved from the root of the host, past the path of the base address, and `//host/x` names another host, which gets the request and its headers.

## Decision

1. **A client refuses a path value that can never be a route value,** before it sends anything.

   | Placeholder | Refused |
   |---|---|
   | a segment the route needs | no value (`null`, `undefined`, empty), `.`, `..` |
   | a placeholder that is part of its segment (`v{version}`, `{name}.{ext}`) | no value |
   | a catch-all placeholder | a segment `.` or `..` anywhere in the value; a leading `/` when the placeholder starts the path |
   | a segment that can be left out (ADR 0028) | `.`, `..` |

   - An empty catch-all value is the empty rest of the path and is sent.
   - For a segment that can be left out, no value leaves it out, as before. An empty string counts as no value.
2. **A segment can be left out only at the end of the path.**
   - A placeholder that something always sent follows (other text, or a segment the route needs) is a segment the route needs, whatever its kind.
   - Of several segments at the end that can be left out, one is left out only together with every later one: a value for a later segment needs a value for it.
3. **Part of a segment is not a dot segment.** With other text around it a value cannot make its segment `.` or `..`, so `..` is sent (`v../info`) and the server reads it as the value. Next to nothing but dots it could, and is checked like a whole segment.
4. **Behind other text a catch-all value may start with `/`.** There it is an empty segment, which the server reads as part of the value.
5. **The error names the parameter and is not an HTTP error.**
   - TypeScript throws a `RangeError`. A `TypeError` is what `fetch` reports a network failure with, and `ApiError` stands for a response with a status.
   - .NET throws an `ArgumentException` with the parameter's name; for `null` where a catch-all value is not nullable, an `ArgumentNullException`.
   - The client methods are asynchronous, so the caller sees the error when it awaits the call.
6. **TypeScript checks every path value.** The runtime helpers `pathSegment`, `pathPart`, `pathRest` and `hasPathValue` in `runtime/http-adapter.ts` encode and check; at run time a value's declared type guarantees nothing.
7. **.NET checks the values whose text is free:** `string`, `Uri`, `byte[]`, `object` and any type without a known text (ADR 0029). The text of a number, a `Guid`, a date or an enum member is neither empty nor a dot segment, so those are written as before. A parameter that admits null on a segment the route needs is checked whatever its type.
8. **The .NET checks are private methods of the client class that calls them** (`PathSegment`, `PathPart`, `PathRest`). A type of their own would share its name with a contract of that name.

## Consequences

- **A call with such a value fails instead of reaching another route.**
- **Breaking for a caller that passed one:**
  - An empty string for an optional segment used to request `/things/opt/`; the segment is now left out. In TypeScript that holds for every value whose text is empty, in .NET for a `string`.
  - `null` for a segment the route needs used to send the word `null` (TypeScript), or an empty segment for some types (.NET). It is now refused.
  - No value for an optional or default-valued segment that is not the end of the path used to leave the segment out, since #153. It is now refused.
  - `..` for a placeholder that is part of a segment is sent as before.
- **Generated output:**
  - TypeScript: the path expression of every operation with a path parameter changes, and `runtime/http-adapter.ts` gains four functions.
  - .NET: path values with free text and path parameters that admit null change, and a client class with such a value gains the checks it calls.
- **Query values are not affected.** They are not part of the path.
- **A value with a `/` in a plain segment is still sent as `%2F`,** which ASP.NET Core does not decode (ADR 0028). That is a wrong value for the action, not another route.
