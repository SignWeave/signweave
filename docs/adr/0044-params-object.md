# ADR 0044: Query and header values are one object in the TypeScript family

Date: 2026-12-31
Status: Accepted

Amends the signatures of ADR 0029 (addendum of 2026-11-25, header parameters), ADR 0031 (what stands next to a query object), ADR 0034 (section 2) and ADR 0041 (sections 4 to 7). Applies to the `typescript`, `vue` and `react` targets. The .NET target, the hub clients and the files under `runtime/` are unchanged.

## Context

A generated method took every value as a parameter of its own (#413). For an action with optional query values that was a row of parameters of the same type:

```csharp
[HttpGet("{customerId}/shipments")]
public Shipment[] List(int customerId, string? status = null, string? carrier = null) => …
```

```ts
list(customerId: number, status?: string | null, carrier?: string | null, options?: RequestOptions)

shipments.list(7, "open", "north");   // ?status=open&carrier=north
```

**Such a call changes its meaning without an error when the backend changes.** With a new optional parameter in front of the others, `List(int customerId, string? country = null, string? status = null, string? carrier = null)`, which is no breaking change for the backend's own C# callers that name their arguments nor for any URL, the regenerated client has `list(customerId, country?, status?, carrier?, options?)`. The call above still compiles and now sends `?country=open&status=north`. Exchanging two parameters does the same, and so does removing one that others follow. Noticing exactly such changes at compile time is what a generated client is for.

The row was also hard to use: `list(7, undefined, undefined, undefined, { signal })` to pass the options, and `list(7, null, "north")` does not say what `"north"` is.

C# has named arguments, so a .NET caller can write `ListAsync(7, carrier: "north")`. TypeScript has none; an object is what its callers use in their place.

## Decision

### 1. One object, `params`, for the plain query values and the header values

```ts
list(customerId: number, params?: ShipmentsListParams, options?: RequestOptions)

shipments.list(7, { status: "open", carrier: "north" });
```

- **In the object:** every query value that is no query object (a value, a collection of values, a dictionary) and every header value. A single value too: the second one the backend adds would otherwise change the shape of the method.
- **Parameters of their own:** a route value, the body or the form, and a query object (ADR 0031). A route value is part of the address: one that is added or removed changes it. A body, a form and a query object are objects with a type already, one of the backend's own or one written into the signature, so their members have names, and a caller often has the object at hand.
- **`options` stays the last parameter** (ADR 0034).
- This is the only shape. There is no option, and the number of values does not matter.

A value the client sends in the query and also writes into a placeholder of the route (`[ModelBinder(Name = "id")] int orderId` under `by/{id}`, requested as `by/7?id=7`) is a query value, so it is a member. The request stays the same.

### 2. The order of the parameters

1. the required route values,
2. the required query objects,
3. the body or the form,
4. `params`, if it is required,
5. the optional route values,
6. the optional query objects,
7. `params`, if it is optional,
8. `options`.

A body that may be left out (ADR 0002, addendum of #337) is the third as well.

What was a parameter and still is one keeps its place relative to the others. **The object is required if one of its members is,** by the rule for a parameter (ADR 0029: no C# default). Otherwise it may be left out, and `undefined` may be passed for it to reach `options`.

### 3. The type of the object

- **An exported interface per method, `<Controller><Action>Params`,** in `rest-client.ts`, also exported by the entry point `client.ts`. The Variables types of ADR 0041 have the same form of name.
- **A member has the name of the action's parameter,** in the order of the action, also where that is a word TypeScript reserves: `{ default: "x" }` needs no renaming, where the parameter was called `default_`. It is not the name in the query (`[FromQuery(Name = "q")] string? search` is `search`), as it was not for the parameter.
- **An optional member is written `status?: string | null | undefined`.** It takes what the parameter took. The `| undefined` makes `{ status: maybeUndefined }` compile under `exactOptionalPropertyTypes` as well, as in a Variables type. `null` is accepted where the parameter accepted it.
- **The `<param>` text of the XML documentation is the comment of the member.** An editor shows it while the object is written. The IR has the text in the new `RestParameter.XmlDoc`; `<inheritdoc/>` is followed to the parameter in the same place of the base method. For now only this type uses it.

### 4. Names

- **The type steps aside as a Variables type does** (ADR 0041, section 7). A schema type of the same name is imported into `rest-client.ts` and `queries.ts` under an alias (`$ShipmentsListParams`) and the generated type keeps its name; of two generated names that come out the same, the later one in the order of the model gets a `_`.
- **The parameters `params` and `options`** are handled as every name of the method's own (#162). A route value or a query object called `params` keeps its name, and the object is `__params` in that method. A query value or header value called `params` or `options` is a member, and members collide with nothing.

### 5. `url()` takes the same arguments without the header values

`url()` takes the parameters that decide the address, in the order of the method, so the object of a call serves both. A header value is no part of an address. Where the object has header values next to query values, the type of the parameter is

```ts
url(id: number, params: Omit<ShipmentsListParams, "tenant">): string
```

and where it has header values only, `url()` has no such parameter. Whether the parameter is required is decided by the query values alone.

**Why `Omit` and not a type of its own or `Pick`:** the three were compared with the compiler. A wrong member gives the same message for all of them, with the type's name at the end:

```text
'tenant' does not exist in type 'Omit<ShipmentsListParams, "tenant">'.
'tenant' does not exist in type 'Pick<ShipmentsListParams, "status" | "carrier" | …>'.
'tenant' does not exist in type 'ShipmentsListUrlParams'.
```

`Omit` says which object is meant and what is missing from it, also in the tooltip of an editor. `Pick` names every member that is there, a list that grows with the action, and leaves the reader to find the one that is not. A type of its own is a second exported name per method with the same members and the same comments, and says nothing about its relation to the first. Members keep their comments and their optionality through `Omit`.

An object in a variable that has the header values too is accepted by `url()`: TypeScript refuses an unknown member only in an object literal. `url()` reads the query values and nothing else. One object of a call is refused: a variable without a type of its own that holds header values alone, where every query value is optional. It has no member in common with what `url()` takes, which TypeScript reports for a variable as well (TS2559). With the type `ShipmentsListParams` on the variable, or with a query value in it, it is accepted.

### 6. TanStack Query (`tanstackQuery: true`)

- **A query factory and a key take the parameters of the method,** without the options: `q.shipments.queries.list(7, { status: "open" })`, `q.shipments.keys.list(7, { status: "open" })`.
- **The object inside a key stays flat:** `["root", "shipments", "list", { customerId, status, carrier }]`, one member per value whatever way it was passed. Entries in a persisted cache and prefixes written by hand keep matching (except the member of a reserved word, below). The members are picked one by one, so a member the type does not know is not in the key.
- **The Variables object of a mutation stays flat** as well: it is the one object already, and its members have names. The generated function hands the values on as the method takes them.
- **A member has the name of the action's parameter** in both, also for a reserved word: `default` where it was `default_`.
- **A query sends the values its key was made with.** The factory copies the object, value by value as the method and the key read them. A spread (`{ ...params }`) reads something else: it loses the getters of a class, and it turns a call without the object into `{}`, whose `constructor` is the one every object inherits. The values were arguments before and could not change; an object a caller keeps and changes later would otherwise be read anew when TanStack fetches again, and the answer to the new values would be stored under the key of the old ones. The copy is of the object itself, not of a collection in it: that was handed on by reference before, too.

### 7. The request is the one of before

For the same values, a client sends the same method, path, query, headers and body, in the same order. `ParamsObjectRequestTests` compares with requests that were recorded from a client of the generator before this change.

## Consequences

- **Breaking for every caller of an operation with query or header values.** Nearly all old calls are compile errors: a text, a number, an array or the options are not assignable to the object, also where every member is optional.
- **Three kinds of old call compile and mean something else** (measured, and held by a test). The changelog and the migration guide name them:
  - **An optional value called `length`,** where every value is optional. TypeScript accepts a text or an array in the place of the object, because it has a `length` itself, and the client sends that number.
  - **An optional dictionary in a variable,** where every value is optional. A type with nothing but an index signature, as `Record<string, string>`, has no member that TypeScript could miss in the other type, so it is assignable to every object type whose members are all optional: to the object, to the options, to an optional query object. The client sends no entry of it. A dictionary written as a literal is refused. Nothing in the generated type prevents it: a member of the type `never`, an iterator that must not be there and an index signature were tried, and the variable is accepted all the same.
  - **A body of no known type next to a required query value.** The query value stood before the body and stands behind it now. The body is `unknown` in the client (a `JsonElement`, an `object`), so it takes the value, and the object takes the old body where that is a variable with a member of the value's name and type.
- **What the backend changes now shows where it matters.** A parameter inserted, moved or removed elsewhere leaves a call as it is. A removed or renamed one is a compile error where it is named (`'status' does not exist in type 'ShipmentsListParams'`), and a new required one is an error at every call. A test holds both sides.
- **Renaming a C# parameter now breaks its callers also where the request stays the same** (`[FromQuery(Name = "q")] string? search` to `text`). A call by position did not notice.
- **The first query or header value of an action adds a parameter in front of `options`.** A call that passes the options there (`get(1, { signal })`) does not compile afterwards: an object without any member of an all-optional type is refused, in a literal and in a variable.
- **What is still passed by position can change silently:** two route values of the same type, or two query objects of the same type, that change places in the action. The method has them in the order of the action's parameters, not in that of the route, so neither the route nor the compiler shows it.
- **An optional value called `constructor`, `toString` or another member of `Object`** makes TypeScript compare the member with the one every object inherits, and refuse an object that leaves it out. A caller writes `{ constructor: undefined }`. A call without the object compiles and sends nothing for it. The parameter before had no such limit. It is accepted: such a query name is not expected, and any other spelling of the member would break the rule of section 3 for it alone.
- **A client is a little larger:** one interface per operation with such values, which no bundle contains.
- **An adapter of one's own is not affected:** `HttpRequest` is unchanged.
- The two client families differ in shape. ADR 0029 and ADR 0031 kept their signatures alike; the values, their rules and the requests still are.

## Rejected

- **Keep the parameters by position.** The silent change above stays, and no lint rule or test of the application finds it before a request goes out with the wrong value.
- **An option** (`parameters: object | positional`). Two shapes of every method to document, to test and to support, and guides whose examples fit half of the readers. Before 1.0.0 the change can be made once for all.
- **A threshold** (an object from the third value, or only where two values have the same type). The shape of a method would change with the number of its values, so an added optional parameter in the backend would break the calls it is meant to leave alone.
- **Accept both, by overloads.** The old form would keep its fault. An editor would show two signatures for each method, errors would name the last overload and not the one that was meant, and a value that is an object itself (a dictionary) could not be told from the object of the values.
- **One object for everything,** route values and body included. `get({ id })` for an operation with one route value says no more than `get(id)`. The body would be wrapped (`{ body: draft }`) or mixed with the query values, where names can collide. Route values are few and required in most cases, and one that is added or removed changes the address, which is a visible change of the API.
- **Query object members in the same object.** ADR 0031 keeps the object whole for reasons that have not changed: the caller has it, and its type is the backend's.
