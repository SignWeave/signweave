# ADR 0031: A query object stays one parameter and is sent member by member

Date: 2026-11-24
Status: Accepted

## Context

ASP.NET Core binds an object from the query when its parameter has `[FromQuery]`: `List([FromQuery] ItemFilter filter)` reads `?Text=a&Page=2&Sort.Field=name`. The model knew a query parameter only as one value or a collection of values, and the clients wrote the object as one (#29):

- **TypeScript** sent `?filter=[object Object]`.
- **.NET** sent the record's `ToString()`.

So such an operation could not be called at all, in any target.

What the query has to look like is decided by model binding, not by the JSON options. `QueryObjectBindingTests` asks a real model binder, with queries written by hand:

- **Keys are property names,** matched without regard to case, or the explicit name on the property (`[FromQuery(Name = …)]`, `[BindProperty(Name = …)]`, `[ModelBinder(Name = …)]`). On a positional record the name is read from the parameter. The JSON wire name (a naming policy, `[JsonPropertyName]`) is not a key.
- **An enum is read by its member name,** not by its wire name (ADR 0029, #163).
- **A collection of values is a repeated key,** a nested object is dot notation (`Sort.Field=name`).
- **A collection of objects and a dictionary need indexed keys** (`Sorts[0].Field=a`, `Labels[k]=v`).
- **The object is created even when no key is sent.**
- **The prefix is all or nothing.** The binder first looks for a key that is the parameter's name or is under it (`filter.Page`). If there is one, it reads every member behind that name, and a key without it (`Size=10`) is no longer read. If there is none, it reads the members without a prefix. With an explicit name on the parameter (`[FromQuery(Name = "f")]`) that name is the prefix, and nothing is read without it.
- **A key that only looks like the prefix counts as one.** For a parameter `term` whose object has a member `Term`, `?Term=x&Limit=3` binds nothing: `Term` is taken for the prefix. A key of another parameter does the same (`Sort.Field` for a parameter `sort`).
- **Two parameters read the same key.** Two objects with a member `Page`, or an object and a plain parameter `page`, both get the value of `?Page=2`.

## Decision

1. **The object stays one parameter of the client method** (`list(filter)`, `ListAsync(filter)`), typed by the object's generated type. The client expands it when it builds the request. Flattening it into method parameters would make every new member of the object a change of the signature, and would lose the object the caller already has.
2. **The IR lists what is sent.** `RestParameter.QueryMembers` is set for a query object and null for a plain value. Each `RestQueryMember` has:
   - `Field`: the name of the field on the object's record that holds the value;
   - `Key`: the whole query key, prefix and nesting included;
   - `Type` and `IsNullable`;
   - `Members`, for a nested object.

   The extractor computes the keys, so both client families send the same ones. The parameter keeps `Location = Query`, its type and its flags.
3. **A key is the name model binding reads:** the C# property name, or the explicit name on the property. It is not the JSON wire name. A client reads the value from its own type, where TypeScript has the wire name (`filter.created`) and .NET the C# name.
4. **No prefix, unless the query would be read wrongly without one.** A query object gets its prefix (`filter.Page=1`) when
   - its parameter has an explicit name, which is then the prefix;
   - one of its keys is also a key of another query object or of a plain query parameter, or is under one; then every object involved gets its prefix, because an object without one would still read the other's keys;
   - a key, its own or another parameter's, is the parameter's name or is under it, because the binder takes that key for the prefix.

   In the last two cases the prefix is the parameter's name. Keys are compared without regard to case. A parameter gets the prefix for all of its keys or for none.
5. **Values are written as plain query values are** (ADR 0029): an enum by its member name, in TypeScript through the lookup of #163; a collection of values as one pair per element. A member that is `null` or `undefined` is left out, and so is the whole object. Both clients check every link on the way to a member, also where the type does not admit null: a caller can pass null anyway.
6. **What the binder never reads is not sent,** without a warning, because nothing the caller could expect to arrive is lost:
   - a value or an array in a property without a public setter (`init` counts as one);
   - a property with `[BindNever]`;
   - a property the client's type does not have (`[JsonIgnore]`).
7. **A collection or an object in a property without a setter is sent.** "No setter, never read" holds for a value only: the binder does not set such a property, but it adds to the collection and sets the members of the object it finds there. Whether the property holds one at run time cannot be read from the source; a key the binder ignores does no harm, a value that is not sent is lost.
8. **What a flat query cannot carry is left out and reported** with the new warning `SW2007`, which names the operation and the member: a collection of objects, a dictionary, an object that contains itself, and a type without a known text (`object`, a type model binding reads from one value through a type converter or its own `TryParse`). `SW2005` is the same for a form member; it keeps its meaning (ADR 0021), so this is a code of its own.
9. **Only an object under an explicit `[FromQuery]` is a query object.** That is a class, record or struct the model has a record for, which is not abstract. A collection of objects or a dictionary as the parameter itself is not one and stays as it was. How `[ApiController]` infers the source of a parameter without an attribute is not changed (#172).

## Consequences

- **An operation with a query object can be called,** from the TypeScript family and from .NET, and both send the same keys. `QueryObjectRoundTripTests` in both generator test projects make the same calls and compare with one table of requests (`QueryObjectCases`), against a hosted controller.
- **Generated output changes only for such operations:** the query of the method. Signatures and types stay. Nothing that worked before changes, so this is not breaking.
- **Values keep the differences plain query values have between the two families.** A `bool` is `True` from .NET and `true` from TypeScript, and a TypeScript caller passes a date as the string it has. Model binding reads both.
- **An object with a prefix and nothing to send can still read another parameter's key.** For `Mixed([FromQuery] Paging paging, [FromQuery] int? page)` the client sends `?page=2` when `paging` has no value. No key has the prefix `paging`, so the binder reads `paging` without one and `paging.Page` becomes 2 as well. The client cannot prevent that: there is no key that says "this object is empty". The action can, by not giving two parameters the same key.
- **A query object none of whose members can be sent** is a parameter without effect. It stays in the signature, and every omitted member has its warning.
- **The model does not say why a member is missing.** Members that are not sent are not listed; the reason is in the warning.
- **Two explicit names that are the same, or an explicit name that is another parameter's key, are not resolved.** The backend reads such a query ambiguously itself.
