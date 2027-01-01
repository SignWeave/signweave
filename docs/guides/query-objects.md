[Documentation](../README.md) › Guides

# Send a query object

A **query object** is an object an action binds from the query with `[FromQuery]`: a filter, a page request. In the client it stays one parameter, and the client sends it member by member under the keys ASP.NET Core's model binding reads.

This page is about an object in the action. Query values the action takes one by one (`List(int page = 1, string? search = null)`) are one object in the TypeScript clients too, but one that SignWeave makes, with a member per value: `list({ page: 2 })` ([The parameters of a method](../reference/typescript-client.md#the-parameters-of-a-method)). An action that has both gives a method with both: `list(filter, { page: 2 })`.

The backend of the examples:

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

## TypeScript, Vue, React

Pass the object as its generated type has it, with the wire names of its members:

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/typescript/query.ts#query -->
```ts
export async function yellowNotes(notes: NotesClient, text: string): Promise<Note[]> {
    // GET /notes?Text=…&Color=Yellow&Tags=home&Tags=urgent&PageSize=50
    const result = await notes.list({ text, color: "yellow", tags: ["home", "urgent"], pageSize: 50 });

    if (result.unexpected || result.status !== 200) throw new Error(`HTTP ${result.status}`);
    return result.body.items;
}
```

- **The keys are the C# property names** (`Text`, `PageSize`), not the wire names you write in TypeScript: model binding does not know the JSON naming policy.
- **An enum is sent by its C# member name** (`Yellow`), although the type has the wire name (`"yellow"`). The client looks it up.
- **A collection is a repeated key** (`Tags=home&Tags=urgent`).
- **A member that is `undefined` or `null` is left out.** `page` is not passed here, so the server uses its default.

## .NET

The .NET examples of this page are from one file with these `using` lines, next to the implicit usings of an SDK project. The types of the backend are in `Notebook.Client.Contracts`, the clients and result records in `Notebook.Client.Rest`:

<!-- snippet: tests/SignWeave.Docs.Tests/Examples/dotnet/QueryAndFiles.cs#files-usings -->
```csharp
using Notebook.Client;
using Notebook.Client.Contracts;
using Notebook.Client.Rest;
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

`Page` is left out here, as a caller of the TypeScript client would leave it out. The record's parameter has the constant of the backend's type (`Page = 1`), and the client sends that value. A member that is `null` is left out of the query, and the server applies its own default.

## What cannot be sent

A flat query cannot carry everything. A member that is a collection of objects, a dictionary of objects or an `IReadOnlyDictionary` is left out of the request with warning `SW2007`. So is a member whose type is that of an object it sits in (`Node? Next` in a class `Node`, whose other members are sent), and a member with a binding source of its own (`[FromHeader]`, `[FromRoute]`). A nested object works, in dot notation (`Sort.Field=name`), and so does a `Dictionary<K, V>` of values, as numbered pairs (`Map[0].Key=a&Map[0].Value=1`, [Dictionaries](../reference/routes-and-url-values.md#dictionaries-in-a-query-or-a-form)).

## See also

- [Query objects](../reference/routes-and-url-values.md#query-objects-fromquery-on-an-object): the keys, the prefix a query object gets where two of them would clash, and every case that is left out.
- [Path parameters](../reference/routes-and-url-values.md#path-parameters): how values in the path are written.
