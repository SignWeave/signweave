[Documentation](../README.md) › Reference

# Request and response shapes

A type does not mean the same when you send it and when you receive it (ADR 0033). The server computes some properties and never reads them:

<!-- illustration: backend source -->
```csharp
public sealed class Customer
{
    public required int Id { get; set; }
    public required string Name { get; set; }
    public string Display => $"{Name} #{Id}";       // written, never read
}

[HttpGet("{id}")] public ActionResult<Customer> Get(int id) => ...;
[HttpPut("{id}")] public ActionResult<Customer> Replace(int id, Customer customer) => ...;
```

**TypeScript, Vue, React:** a type that is sent and received, and differs between the two, is generated twice. The type's name is what you receive; the name with `Input` is what you send.

<!-- illustration: generated types and their use -->
```ts
export interface Customer { id: number; name: string; display: string; }
export interface CustomerInput { id: number; name: string; }

// replace(id: number, body: CustomerInput): Promise<ApiResponse<200, Customer> | UnexpectedResponse>
const customer = await ok(customers.get(1));
customer.name = "changed";
await customers.replace(customer.id, customer);                 // a Customer is a CustomerInput
await customers.replace(2, { id: 2, name: "new" });            // nothing to make up for `display`
```

- **One type where one is enough.** A type that is only sent (a query object, a request body) or only received keeps its name, in the shape of its direction. A type that is the same either way is generated once.
- **The `Input` type goes all the way down.** A field of `CustomerInput` whose type has two shapes is that type's `Input`, and so is an element, a dictionary value, a type argument (`Page<CustomerInput>`) and a variant of a union.
- **What you received you can send back** without a cast. TypeScript refuses it for a type with one of these:
  - a member your backend requires explicitly (`required`, `[Required]`, `[JsonRequired]`, and `[BindRequired]` in a query object) and may leave out when it writes, see [Optional fields](#optional-fields);
  - a member the server reads and never writes (`[JsonIgnore(Condition = JsonIgnoreCondition.WhenWriting)]`, or a getter that is not public), if a request needs it;
  - a number the server writes as a string (`WriteAsString`): it is `` `${number}` `` when received and `number` when sent. A `float` or `double` it may write as `"NaN"` or `"Infinity"` (`AllowNamedFloatingPointLiterals`) has those names when received only, see [Serialization settings](serialization.md#what-is-detected);
  - a member of a query object or a form object whose type parses itself: it is an object when received and a `string` when sent, see [Query objects](routes-and-url-values.md#query-objects-fromquery-on-an-object);
  - a derived type listed without a discriminator (`[JsonDerivedType(typeof(Dog))]`): the server writes it and reads it as the base, so it is a variant of the received union only. TypeScript refuses it where the base is abstract. Where the base is not abstract, TypeScript accepts the value as the base, and the server drops the fields of the derived type.
- **What the server reads** is what System.Text.Json reads: a property with a public setter or `init`, a parameter of the constructor (a positional record), a non-public setter with `[JsonInclude]`, a field with `[JsonInclude]`, and every public field under `IncludeFields = true`. It reads a `readonly` field only through a parameter of the constructor. It does not read a getter-only property (except an object, or a collection other than an array, with `[JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)]` on the property or on the class that has it), a property with a non-public setter that is not a parameter of the constructor, or one with `[JsonIgnore(Condition = JsonIgnoreCondition.WhenReading)]`. For a query object, model binding decides: it also fills a collection or an object in a property without a setter, and it never sets a field or a non-public property. Where the same type is also a JSON body, the query or form parameter leaves those members out (`Omit<…>` in TypeScript, init properties in .NET), and the body has them ([ADR 0042](../adr/0042-json-model-gaps.md)).
- **What the server writes** is what System.Text.Json writes: every public property with a getter, a field or a non-public property with `[JsonInclude]`, and every public field under `IncludeFields = true`. It does not write a member with `[JsonIgnore(Condition = JsonIgnoreCondition.WhenWriting)]`. Under `IgnoreReadOnlyFields` it skips a `readonly` field, unless that field is a collection. Under `IgnoreReadOnlyProperties` it skips a property without a public setter, unless that property is a collection, or has a non-public setter and `[JsonInclude]`.
- **A type you included explicitly** (`[ClientInclude]`, an `include` entry by name) and that no generated method uses counts as sent and received: nothing says how you use it, so it gets an `Input` type when the two shapes differ.
- **A base class nothing names** has no interface: its members are in the interfaces of the types derived from it.
- **A property a constructor binds is read:** for a positional record, and for a derived class whose constructor passes it on to its base.
- **`<Name>Input` may already be taken.** If your backend has a type of that name, that type keeps it, and the request shape gets a `_` behind it: `MoneyInput_` for `Money`. Another `_` is added until the name is free. The names come out the same on every run. To get a name of your choice, rename the type with `[ClientRename]`; a rename of the type renames its `Input` type too.

## Optional fields

Whether a key may be absent is a question with two answers, one per direction:

<!-- illustration: backend source -->
```csharp
public sealed class Customer
{
    public required string Name { get; init; }
    public string? Note { get; set; }
}
```

<!-- illustration: generated types -->
```ts
export interface Customer { name: string; note: string | null; }          // received: the server always writes the key
export interface CustomerInput { name: string; note?: string | null; }    // sent: you may leave it out
```

- **In a response a field is optional only if the server can leave its key out.** System.Text.Json writes every property, a `null` as `null`, unless an ignore condition says otherwise:
  - `DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull` in `AddJsonOptions` makes every nullable response field optional; `WhenWritingDefault` also every value type, whose default is left out (`count?: number`);
  - `[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]` (or `WhenWritingDefault`) does the same for one property, and `[JsonIgnore(Condition = JsonIgnoreCondition.Never)]` exempts one from the options.
- **Code without nullable annotations says nothing about null** (a project without `<Nullable>enable</Nullable>`, or `#nullable disable`), and the server writes a reference nobody set as `null`. So every member of a reference type (`string`, an object, a list) in a JSON body, a hub event or a query object is `T | null` there, `T?` in .NET, as the body of a response and the result of a hub method are (#354). Put `[Required]` on a member that is never null, for a positional record on its parameter: the server refuses a request with a null for it, and the clients have it without. A project with annotations is not affected.
- **In a request a field is optional as before:** when it has a default, an initializer or a nullable type, and is not `required`. A query object and a form add one case, see [What a missing key gets](#what-a-missing-key-gets).
- **`[BindRequired]` makes a member of a query object required** whatever its initializer: model binding refuses a query or a form without its key. It counts on the property, and for a positional record on the constructor's parameter, which is what the binder asks; on a class it counts for every property of the object that is bound, inherited ones included, and not for a constructor's parameters. **In a JSON body it means nothing:** the serializer does not read it, and a type that is only a body is not changed by it. A type that is both has the member required.
- **A required member of a query object is not nullable.** A query has no null: a client leaves the value out, and the server refuses the request. So `[Required] int? Limit` and `[BindRequired] string? Tag` are `limit: number` and `tag: string` there (`int`, `string` in .NET). In a type that is only a JSON body such a member keeps its `| null`. A type that is a query object and a JSON body has the member without `null` in both.
- **`[BindNever]` takes a member out of a query object's type,** when the type is not a JSON body as well: the server never reads it.
- **A member the class overrides or hides is bound once, as the class has it** (#485): an `override` with the attributes of what it overrides (`[Required]`, `[BindRequired]`, `[BindNever]`, an explicit name), a member declared with `new` with its own only. What the class does not bind (`[BindNever]` on the override, a getter-only `new`) is not asked for. In the .NET client the record inherits the property of its base where that one fits, and has a `new` property of its own where the class gives the member another type, a null or another name in JSON. `[Required]` of an overridden member counts in a JSON body too, `[JsonRequired]` does not: the serializer reads it on the property alone.
- **A request never needs a key the response may lack.** Where the server leaves a member out (a `null` under `WhenWritingNull`, a default under `WhenWritingDefault`), it also reads a request without the key as that null or default. So `record Memo(string Name, string? Text)` under `WhenWritingNull` is `text?: string | null` both ways and stays one type. Only a member you require explicitly (`required`, `[Required]`, `[JsonRequired]`, and `[BindRequired]` in a query object) stays required: the server refuses a request without it, and for such a type what you received may lack the key you have to send.
- **`| null` does not depend on any of this.** A field that is left out when `null` keeps `| null`.
- **A type whose two answers differ gets its `Input` type,** like one with a computed property. A positional record without default values has the same answer twice and stays one type. Under `WhenWritingNull` or `WhenWritingDefault` fewer types differ, because the members the server leaves out are optional both ways.
- **`ProblemDetails`** keeps its optional members: ASP.NET Core leaves them out when they are null.
- SignWeave reads `DefaultIgnoreCondition` from your `Program.cs`, like the naming policy. If it cannot see it there, [pin it](serialization.md#forcing-the-rest-json-options-escape-hatch).

**.NET:** one record per type. A record that is only sent has no property the server never reads, and a record that is only received none the server never writes. A record that is sent and received keeps all of them, so its constructor still takes a value for `Display`, which the server ignores.

### What a missing key gets

"Default" is not one thing: what the server does with a member whose key a request leaves out depends on where it reads the member from. For a JSON body System.Text.Json decides, for a query object and a form model binding. Asked of a hosted backend under `[ApiController]` with nullable reference types on, for an `int` member `X` (an object, or a positional record where it says so), and below it for a member of a reference type (`MissingMemberBindingTests`, `NullForgivingBindingTests`):

| The member | JSON body | Query object | Form |
|---|---|---|---|
| with an initializer, `int X { get; set; } = 5` | the initializer | the initializer | the initializer |
| a positional record's parameter with a default, `record R(int X = 5)` | the default | the default | the default |
| none, `int X { get; set; }` | `0` | `0` | `0` |
| a positional record's parameter without a default, `record R(int X)` | `0` | `0` | `0` |
| `required int X` | 400 | `0`, but required in the client (below) | `0`, but required in the client (below) |
| `[Required] int X` | `0` | `0` | `0` |
| `[BindRequired] int X` | `0` | 400 | 400 |
| `[JsonRequired] int X` | 400 | `0` | `0` |
| a `string` without an initializer, also a positional parameter | 400 | 400 | 400 |
| a `string` with an initializer | the initializer | the initializer | the initializer |
| a `string`, an object or a list with `= default!` or `= null!` | 400 | 400 | 400 |
| a `string` with `= ""` or `= string.Empty`, an object with `= new()` whose type demands no member (below), a list with `= new()` or `= []` | the initializer | the initializer | the initializer |
| an object or a list without an initializer | 400 | 400 | 400 |
| a collection that may be `null` (`int[]?`, `List<int>?`, `HashSet<int>?`, `IEnumerable<int>?`) | `null` | `null` | `null` |
| an array, a list, a set, an `IEnumerable<int>` without an initializer | 400 | 400, and an empty one cannot be sent (below) | 400, the same |
| the same with `= []` | `[]` | `[]` | `[]` |
| a list with `[Required]` and `= []` | `[]` | `[]` | `[]` |
| a list with `[Required]`, no initializer | 400 | 400 | 400 |
| a list with the `required` modifier and `= []` | 400 | `[]` | `[]` |
| a list with the `required` modifier, no initializer | 400 | 400 | 400 |
| a list with `[BindRequired]` and `= []` | `[]` | 400 | 400 |
| a list or an array without nullable annotations | `null` | `null` | `null` |
| the same with `[Required]` | 400 | 400 | 400 |
| the same with `[BindRequired]` | `null` | 400 | 400 |
| a positional record's `List<int> X` / `List<int> X = default!` | 400 / `null` | 400 / `null` | 400 / `null` |
| a list a constructor sets (`public C() { X = []; }`), also a base's constructor, also through a method it calls | `[]` | `[]` | `[]` |
| a list with a getter of its own (`get => _x ??= []`) | `[]` | `[]` | `[]` |
| a collection parameter with `[BindRequired]` / with `[Required]` | | 400 / `[]` | |
| a collection parameter of the action (`[FromQuery] int[] ids`, also `int[]?`, also `[FromForm]`) | | `[]` | `[]` |
| a struct (`Point P`, a `record struct`, `Point?`), whatever is sent | | its default, `null` for `Point?`: never bound | its default: never bound |
| a struct or a class that parses itself (`IParsable<T>`, a type converter) | | one value in its own text (`P=1,2`); its members are no keys | the same |
| a class (`Box P { get; set; } = new()`) | | its members in dot notation (`P.X=1&P.Y=2`) | the same |
| a dictionary that may be `null` (`Dictionary<string, string>?`) | | `null` | `null` |
| a dictionary with `= new()`, or with a getter only | | `{}` | `{}` |
| a dictionary without an initializer, also `= null!` | | 400, and an empty one is sent as `Tags=` (below) | 400, the same |
| a dictionary parameter of the action (`[FromQuery] Dictionary<string, string> map`, also `?`, also `[FromForm]`) | | `{}`, or all the other keys of the query (below) | the same, with the form's keys |
| the same with `[BindRequired]` | | 400, also for `map=` | 400, also for `map=` |
| a dictionary member with `[BindRequired]` | | 400 without the key; `Tags=` gives `{}` | the same |
| an `IReadOnlyDictionary` member / parameter, whatever is sent | | `null`: never bound / the action fails | |
| a positional record's parameter `string X = default!` | `null` | `null` | `null` |
| a `string`, an object or a list without nullable annotations (`#nullable disable`) | `null` | `null` | `null` |

What the generated request type makes of it:

- **A value type that is not nullable** (a number, `bool`, an enum, a date, a `Guid`) **is optional in a type that is only a query object or a form**, unless `[BindRequired]` or the `required` modifier is on it: `public bool Descending { get; init; }` is `Descending?: boolean | undefined`. `[Required]` and `[JsonRequired]` do not make it required there: neither refuses a request without the key, since the member has a value by then. This holds for the members of an object nested in a query object as well.
- **`required` is a deliberate exception:** it keeps such a member required in a query object and a form. The server would accept the missing key and bind `0`; the client asks for the value because the backend's code says `required`. Asking costs a caller an argument, never a refused request.
- **A type that is a JSON body somewhere,** also inside another body, or the argument of a hub method, **is the serializer's in every use:** its members are required as in a body, also where the type is a query object. A form field whose DTO is such a type stays required too.
- **JSON bodies are unchanged:** a missing value there is its default as well, but a body member keeps the rules of [Optional fields](#optional-fields).
- **A text that may not be null** (`string X`) stays required everywhere: the framework validates it as required and refuses a request without it, an empty one in a query or a form too.
- **The null-forgiving default is no value** (#274): a reference that may not be null with `= default!`, `= null!` or `= default(string)!` is null when the key is missing, and the framework refuses that as it refuses a member without an initializer. Such a member is required in a JSON body, a query object and a form. An initializer that gives a value (`= ""`, `= string.Empty`, `= new()`, `= []`) makes the member optional, except an object whose type demands a member (next point); so does a positional parameter's default, also `= default!`, which the framework does not validate. A value type is not affected: `int X = default!` is `0`.
- **An object with `= new()` whose type demands a member** (`[Required]`, or a reference that may not be null and has no initializer, at any depth) is refused when its key is missing (#294): the server creates the object, and the demanded member in it has no value. This holds for a JSON body, a query object and a form. The member is required in the type of a query object, also where that type is a JSON body as well, and in a form. In a type that is only a JSON body it stays optional in TypeScript, and so it does where a hub uses the type: give it a value there.
- **An empty collection has no representation in a query or a form** (#275): it is no key, and that is all a client can send for it. The server refuses a query or a form without the key of a collection exactly where `[BindRequired]` is on it, or where it is null without the key and model validation demands it (`[Required]`, or a type that may not be null in a nullable context). The client counts a collection as null without its key **only when nothing in the type's source can have set it**: no initializer (or the null-forgiving one), no constructor of the type or of a base that sets it or calls a method, no getter of its own, and every base's source at hand; a positional parameter without a default as well. A collection parameter of the action is refused empty only with `[BindRequired]`. There the member is required, also in a form, its doc comment says that it must not be empty, and the client refuses an empty one before the request with an error that names it, as it refuses an empty path value: a `RangeError` in TypeScript (`The collection 'Ids' must not be empty: …`), an `ArgumentException` naming the parameter in .NET. Everywhere else the server accepts no key (an initializer, also with `[Required]` or the `required` modifier, a nullable member, a member without nullable annotations, a parameter of the action), and an empty collection is simply not sent. There `[Required]` keeps the member required in the type, and in a query object the `required` modifier does too, but an empty one is accepted. In a form such a collection with the `required` modifier alone is optional. An `IEnumerable<T>` initialised with `[]` keeps that empty array in a query object and a form and drops the values a request sends: model binding cannot add to it; use a list or an array there.
- **A struct member of a query object is no part of its request type** (#276): model binding sets the members of a copy, which is lost, so the server never binds it, and a client could not send it either (`SW2007`). A type that is also a JSON body keeps it, since the serializer reads it there. A struct that parses itself is read from one text. Since #315 it is sent as that text, a `string` in the type, like a class that parses itself: optional, unless the server demands the key (`[BindRequired]`, `[Required]` on a nullable member, a class that may not be null and has no initializer). Where the type is a JSON body or a response as well, the .NET client leaves the member out of the query, with warning `SW2007` ([Query objects](routes-and-url-values.md#query-objects-fromquery-on-an-object)). Any other class is sent by its members.
- **A dictionary has a key of its own when it is empty** (#290, `DictionaryBindingTests`): `Tags=` gives the action an empty one, also where the server refuses a request without the key. So the client sends an empty dictionary member as it is. A dictionary member is required where the server refuses a request without its key, as a collection is. A dictionary *parameter* without its key is filled with all the other keys of the query or the form, so the client sends `map=` for a parameter that is `null` as well; with `[BindRequired]` the server refuses even `map=`, in the query and in a form, and the client refuses an empty one before the request. A member with `[BindRequired]` accepts `Tags=`, so the client sends an empty one. A dictionary the client cannot send (objects as values, an `IReadOnlyDictionary`, which model binding never sets) is no part of the request type of a type that is only a query object (`SW2007`). How the entries are sent: [Dictionaries in a query or a form](routes-and-url-values.md#dictionaries-in-a-query-or-a-form).
- **Without nullable annotations** nothing is validated, and a missing key is `null` in every source. The client still asks for such a member, which costs a caller an argument and never a refused request. In a JSON body and a query object it accepts a `null`, and a query object leaves that out. A form asks for a value.
- **An explicit `undefined`** is accepted by an optional member of a type that is only a query object, and by an optional form field: `Page?: number | undefined`. The client leaves such a value out of the request, so it is the same as leaving the key out, also under `exactOptionalPropertyTypes`. A body's optional member does not take it: there `JSON.stringify` drops it, and the type says what the server's type says.
- **.NET:** a member of a query object's record has no constant to default to, so a caller still passes a value, which is what the server would have assumed. A form field of such a member is `int? Copies = null` in the operation's form record, behind the fields that have to be given, and left out when `null`.

### Members a caller may leave out in .NET

The members at the end of a record that a request may leave out have a default, so you can leave them out when you build it. The backend's `record NoteFilter(string? Text = null, int Page = 1, int Size = 20)` gives `new NoteFilter(Size: 50)`.

- **Leaving a member out gives the server its own default,** as leaving the key out of the request would:
  - **a nullable member** defaults to `null`, and a `null` there is not sent: the key is missing from the JSON body, and from a query or a form. The server applies whatever default it has, a constant, an initializer or what its constructor sets;
  - **a value that is not nullable** (`int`, `bool`, an enum) defaults to the constant of the backend's type (`int Page = 1`) and is sent. Without a constant there it has no default.
- **A text or a collection that is not nullable has no default** (`string Title = ""`, `List<string> Tags = []`): pass a value. An empty text is not the same as no key; in a query the server refuses it.
- **A member whose type is a type parameter has no default** (`T? Value` in `Result<T>`, #301): where `T` is a value type, `T?` is `T` itself and has no `null` that could stand for a missing key. Pass a value; a `null` is sent as `null`.
- **No parameter is moved.** The order is the one of the backend's type, a base's members first, as it was before records had defaults. Only the members behind the last one that has to be given get a default; a member a request may leave out that stands before it is an ordinary argument. Arguments passed by position keep their meaning.
- **You cannot send an explicit `null`** for a nullable member at the end of a record: it is left out. That matters where the backend's default is not `null` (`string? Hint = "none"`: the server has `"none"`, where a `null` in the body used to give it `null`), and where the backend tells a missing key from `null`.
- **The constant is the one of the backend at generation time.** When the backend changes `Page = 1` to `Page = 2`, a client generated before still sends `1` for a member you left out. Regenerate, as for any other change of the contract.
- **A record that is only received is unchanged.** The serializer builds it, and what a request may leave out says nothing about it.
- **One case has no default although the backend has a constant:** a value the server may leave out of a response (see [Optional fields](#optional-fields)), in a record the client also reads. System.Text.Json fills a missing key with the parameter's default, so `Page = 1` would turn a `0` the server left out under `WhenWritingDefault` into a `1`.
