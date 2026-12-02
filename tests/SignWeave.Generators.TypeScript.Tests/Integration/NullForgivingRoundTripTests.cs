using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #274: a reference that may not be null, initialised with <c>= default!</c> or <c>= null!</c>,
/// is required in a query object, a form and a JSON body, where the server refuses a request
/// without its key; an initializer that gives a value keeps the member optional. What the
/// framework does is pinned by <c>NullForgivingBindingTests</c> in the .NET generator's tests.
/// </summary>
public sealed class NullForgivingRoundTripTests
{
    private const string Backend = """
        using Microsoft.AspNetCore.Mvc;

        namespace Backend;

        public class NoteFilter { public string Text { get; init; } = default!; public string Tag { get; init; } = ""; }
        public class NoteSheet { public string Title { get; set; } = null!; public string Note { get; set; } = string.Empty; }
        public class NoteBody { public string Text { get; set; } = default!; public List<int> Ids { get; set; } = []; }

        [ApiController, Route("api/notes")]
        public class NotesController : ControllerBase
        {
            [HttpGet] public string[] Find([FromQuery] NoteFilter filter) => [$"{filter.Text}|{filter.Tag}"];
            [HttpPost("sheet")] public string[] Print([FromForm] NoteSheet sheet) => [$"{sheet.Title}|{sheet.Note}"];
            [HttpPost] public string[] Add(NoteBody body) => [$"{body.Text}|{body.Ids.Count}"];
        }
        """;

    private static readonly Lazy<IReadOnlyList<EmittedFile>> Files = new(() => RecordedRequests.Generate(InlineBackend.Compile(Backend)));

    private static string File(string path) => Files.Value.First(f => f.RelativePath == path).Contents;

    [Fact]
    public void A_Null_Forgiving_Default_Is_Required_And_A_Value_Is_Optional()
    {
        var schema = File("schema.ts");

        Assert.Contains("export interface NoteFilter {\n    Text: string;\n    Tag?: string | undefined;\n}", schema, StringComparison.Ordinal);
        Assert.Contains("export interface NoteBody {\n    Text: string;\n    Ids?: number[];\n}", schema, StringComparison.Ordinal);
        Assert.Contains("print(form: { title: string; note?: string | undefined }, options?: RequestOptions)", File("rest-client.ts"), StringComparison.Ordinal);
    }

    private const string Script = """
        import { createNotesClient } from "./rest-client";
        import { adapter } from "./recorder";
        import { ok } from "./runtime/http-adapter";

        async function main(): Promise<void> {
            const notes = createNotesClient(adapter);
            console.log("RESULT " + JSON.stringify(await ok(notes.find({ Text: "a" }))));
            console.log("RESULT " + JSON.stringify(await ok(notes.print({ title: "t" }))));
            console.log("RESULT " + JSON.stringify(await ok(notes.add({ Text: "b" }))));
        }

        void main();
        """;

    [TypeScriptFact]
    public async Task What_The_Type_Lets_A_Caller_Leave_Out_The_Server_Accepts()
    {
        await using var backend = await InlineBackend.HostAsync(Backend);

        var results = await ReplayedResponses.RoundTripAsync(Files.Value, Script, backend.Http);

        Assert.Equal(["""["a|"]""", """["t|"]""", """["b|0"]"""], results.Select(r => r.GetRawText()));
    }
}
