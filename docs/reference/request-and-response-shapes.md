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

// replace(id: number, body: CustomerInput): Promise<Customer>
const customer = await customers.get(1);
customer.name = "changed";
await customers.replace(customer.id, customer);                 // a Customer is a CustomerInput
await customers.replace(2, { id: 2, name: "new" });            // nothing to make up for `display`
```

- **One type where one is enough.** A type that is only sent (a query object, a request body) or only received keeps its name, in the shape of its direction. A type that is the same either way is generated once.
- **The `Input` type goes all the way down.** A field of `CustomerInput` whose type has two shapes is that type's `Input`, and so is an element, a dictionary value, a type argument (`Page<CustomerInput>`) and a variant of a union.
- **What you received you can send back** without a cast. The one exception: a member your backend requires explicitly (`required`, `[Required]`, `[JsonRequired]`) and leaves out when it writes, see [Optional fields](#optional-fields).
- **What the server reads** is what System.Text.Json reads: a property with a public setter or `init`, a parameter of the constructor (a positional record), a non-public setter with `[JsonInclude]`. It does not read a getter-only property, a property with a non-public setter, or one with `[JsonIgnore(Condition = JsonIgnoreCondition.WhenReading)]`. For a query object, model binding decides: it also fills a collection or an object in a property without a setter.
- **A type you included explicitly** (`[ClientInclude]`, an `include` entry by name) and that no generated method uses counts as sent and received: nothing says how you use it, so it gets an `Input` type when the two shapes differ.
- **A base class nothing names** has no interface: its members are in the interfaces of the types derived from it.
- **A property a constructor binds is read:** for a positional record, and for a derived class whose constructor passes it on to its base.
- **`<Name>Input` is a name like any other.** If your backend has a type of that name, generation fails with a [name collision](configuration.md#name-collisions); rename one of the two with `[ClientRename]`. A rename of the type renames its `Input` type too.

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
- **In a request a field is optional as before:** when it has a default, an initializer or a nullable type, and is not `required`.
- **`[BindRequired]` makes a member of a query object required** whatever its initializer: model binding refuses a query or a form without its key. It counts on the property, and for a positional record on the constructor's parameter, which is what the binder asks; on a class it counts for every property of the object that is bound, inherited ones included, and not for a constructor's parameters. **In a JSON body it means nothing:** the serializer does not read it, and a type that is only a body is not changed by it. A type that is both has the member required.
- **A required member of a query object is not nullable.** A query has no null: a client leaves the value out, and the server refuses the request. So `[Required] int? Limit` and `[BindRequired] string? Tag` are `limit: number` and `tag: string` there (`int`, `string` in .NET). In a JSON body such a member keeps its `| null`.
- **`[BindNever]` takes a member out of a query object's type,** when the type is not a JSON body as well: the server never reads it.
- **A request never needs a key the response may lack.** Where the server leaves a member out (a `null` under `WhenWritingNull`, a default under `WhenWritingDefault`), it also reads a request without the key as that null or default. So `record Memo(string Name, string? Text)` under `WhenWritingNull` is `text?: string | null` both ways and stays one type. Only a member you require explicitly (`required`, `[Required]`, `[JsonRequired]`) stays required: the server refuses a request without it, and for such a type what you received may lack the key you have to send.
- **`| null` does not depend on any of this.** A field that is left out when `null` keeps `| null`.
- **A type whose two answers differ gets its `Input` type,** like one with a computed property. A positional record without default values has the same answer twice and stays one type. Under `WhenWritingNull` or `WhenWritingDefault` fewer types differ, because the members the server leaves out are optional both ways.
- **`ProblemDetails`** keeps its optional members: ASP.NET Core leaves them out when they are null.
- SignWeave reads `DefaultIgnoreCondition` from your `Program.cs`, like the naming policy. If it cannot see it there, [pin it](serialization.md#forcing-the-rest-json-options-escape-hatch).

**.NET:** one record per type. A record that is only sent has no property the server never reads, and a record that is only received none the server never writes. A record that is sent and received keeps all of them, so its constructor still takes a value for `Display`, which the server ignores.

### Members a caller may leave out in .NET

The members at the end of a record that a request may leave out have a default, so you can leave them out when you build it. The backend's `record NoteFilter(string? Text = null, int Page = 1, int Size = 20)` gives `new NoteFilter(Size: 50)`.

- **Leaving a member out gives the server its own default,** as leaving the key out of the request would:
  - **a nullable member** defaults to `null`, and a `null` there is not sent: the key is missing from the JSON body, and from a query or a form. The server applies whatever default it has, a constant, an initializer or what its constructor sets;
  - **a value that is not nullable** (`int`, `bool`, an enum) defaults to the constant of the backend's type (`int Page = 1`) and is sent. Without a constant there it has no default.
- **A text or a collection that is not nullable has no default** (`string Title = ""`, `List<string> Tags = []`): pass a value. An empty text is not the same as no key; in a query the server refuses it.
- **No parameter is moved.** The order is the one of the backend's type, a base's members first, as it was before records had defaults. Only the members behind the last one that has to be given get a default; a member a request may leave out that stands before it is an ordinary argument. Arguments passed by position keep their meaning.
- **You cannot send an explicit `null`** for a nullable member at the end of a record: it is left out. That matters where the backend's default is not `null` (`string? Hint = "none"`: the server has `"none"`, where a `null` in the body used to give it `null`), and where the backend tells a missing key from `null`.
- **The constant is the one of the backend at generation time.** When the backend changes `Page = 1` to `Page = 2`, a client generated before still sends `1` for a member you left out. Regenerate, as for any other change of the contract.
- **A record that is only received is unchanged.** The serializer builds it, and what a request may leave out says nothing about it.
- **One case has no default although the backend has a constant:** a value the server may leave out of a response (see [Optional fields](#optional-fields)), in a record the client also reads. System.Text.Json fills a missing key with the parameter's default, so `Page = 1` would turn a `0` the server left out under `WhenWritingDefault` into a `1`.
