using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #275: an empty collection has no representation in a query or a form; no key is all a client
/// can send for it. Where the server refuses a request without the key (a member of a query object
/// or a form that may not be null and has no initializer), the client refuses an empty collection
/// before the request with a RangeError that names it, as it refuses an empty path value. Where the
/// server accepts no key (an initializer, a nullable member, a parameter), the member may be left
/// out and an empty collection is not sent. What the framework does is pinned by
/// <c>CollectionBindingTests</c> in the .NET generator's tests.
/// </summary>
public sealed class EmptyCollectionRoundTripTests
{
    private const string Backend = """
        using System.ComponentModel.DataAnnotations;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.AspNetCore.Mvc.ModelBinding;

        namespace Backend;

        public class IdFilter { public List<int> Ids { get; init; } public List<int> Tags { get; init; } = []; public int[]? More { get; init; } }
        public class IdSheet { public List<int> Ids { get; set; } public HashSet<int> Tags { get; set; } = []; }
        // The server reads none of these without its key as a refusal.
        public class Lenient { [Required] public List<int> Marked { get; set; } = []; public required List<int> Modified { get; set; } = []; }
        #nullable disable
        public class Loose { public List<int> Ids { get; set; } [BindRequired] public List<int> Must { get; set; } }
        #nullable restore
        public class Built { public Built() { Ids = []; } public List<int> Ids { get; set; } }
        public class WithIds { protected WithIds() { Ids = new(); } public List<int> Ids { get; set; } }
        public class BuiltBelow : WithIds { }

        [ApiController, Route("api/ids")]
        public class IdsController : ControllerBase
        {
            private static string Show(IEnumerable<int>? x) => x is null ? "null" : $"[{string.Join(",", x)}]";

            [HttpGet] public string[] Find([FromQuery] IdFilter filter) => [$"{Show(filter.Ids)} {Show(filter.Tags)} {Show(filter.More)}"];
            [HttpPost] public string[] Print([FromForm] IdSheet sheet) => [$"{Show(sheet.Ids)} {Show(sheet.Tags)}"];
            [HttpGet("plain")] public string[] Plain([FromQuery] int[] ids) => [Show(ids)];
            [HttpGet("lenient")] public string[] Lenient([FromQuery] Lenient value) => [$"{Show(value.Marked)} {Show(value.Modified)}"];
            [HttpPost("lenient")] public string[] LenientForm([FromForm] Lenient value) => [$"{Show(value.Marked)} {Show(value.Modified)}"];
            [HttpGet("loose")] public string[] Loose([FromQuery] Loose value) => [$"{Show(value.Ids)} {Show(value.Must)}"];
            [HttpPost("loose")] public string[] LooseForm([FromForm] Loose value) => [$"{Show(value.Ids)} {Show(value.Must)}"];
            [HttpGet("built")] public string[] BuiltQuery([FromQuery] Built value) => [Show(value.Ids)];
            [HttpPost("built")] public string[] BuiltForm([FromForm] BuiltBelow value) => [Show(value.Ids)];
            [HttpGet("must")] public string[] Must([FromQuery, BindRequired] List<int> ids) => [Show(ids)];
            [HttpGet("marked")] public string[] Marked([FromQuery, Required] List<int> ids) => [Show(ids)];
        }
        """;

    private const string LenientScript = """
        import { createIdsClient } from "./rest-client";
        import { adapter } from "./recorder";
        import { ok } from "./runtime/http-adapter";

        async function attempt(call: () => Promise<unknown>): Promise<void> {
            try {
                console.log("RESULT " + JSON.stringify(await call()));
            } catch (error) {
                console.log("RESULT " + JSON.stringify(error instanceof RangeError ? "RangeError: " + error.message : String(error)));
            }
        }

        async function main(): Promise<void> {
            const ids = createIdsClient(adapter);
            await attempt(() => ok(ids.lenient({ Marked: [], Modified: [] })));
            await attempt(() => ok(ids.lenientForm({ marked: [], modified: [] })));
            await attempt(() => ok(ids.loose({ Ids: [], Must: [7] })));
            await attempt(() => ok(ids.looseForm({ ids: [], must: [7] })));
            await attempt(() => ok(ids.loose({ Ids: [1], Must: [] })));
            await attempt(() => ok(ids.builtQuery({ Ids: [] })));
            await attempt(() => ok(ids.builtForm({ ids: [] })));
            await attempt(() => ok(ids.must({ ids: [] })));
            await attempt(() => ok(ids.marked({ ids: [] })));
        }

        void main();
        """;

    [TypeScriptFact]
    public async Task An_Empty_Collection_The_Server_Accepts_Without_Its_Key_Is_Not_Refused()
    {
        // [Required] with an initializer, the required modifier with one, and a collection without
        // nullable annotations: the server binds the initializer or null. [BindRequired] demands the key.
        await using var backend = await InlineBackend.HostAsync(Backend);

        var results = await ReplayedResponses.RoundTripAsync(Files.Value, LenientScript, backend.Http);

        Assert.Equal(
            [
                """["[] []"]""",
                """["[] []"]""",
                """["null [7]"]""",
                """["null [7]"]""",
                "\"RangeError: The collection 'Must' must not be empty: a query or a form has no representation for an empty one, and the server refuses a request without it.\"",
                // A constructor sets the collection, also a base's: the server has it without the key.
                """["[]"]""",
                """["[]"]""",
                // A parameter with [BindRequired] demands its key; one with [Required] is an empty collection.
                "\"RangeError: The collection 'ids' must not be empty: a query or a form has no representation for an empty one, and the server refuses a request without it.\"",
                """["[]"]""",
            ],
            results.Select(r => r.GetRawText()));
        Assert.Contains("builtForm(form: { ids?: number[] | undefined }", File("rest-client.ts"), StringComparison.Ordinal);
        Assert.Contains("lenientForm(form: { marked: number[]; modified?: number[] | undefined }", File("rest-client.ts"), StringComparison.Ordinal);
        Assert.Contains("looseForm(form: { ids?: number[] | undefined; must: number[] }", File("rest-client.ts"), StringComparison.Ordinal);
    }

    private static readonly Lazy<IReadOnlyList<EmittedFile>> Files = new(() => RecordedRequests.Generate(InlineBackend.Compile(Backend)));

    private static string File(string path) => Files.Value.First(f => f.RelativePath == path).Contents;

    [Fact]
    public void A_Collection_The_Server_Needs_Is_Required_And_The_Others_Are_Optional()
    {
        Assert.Contains(
            "export interface IdFilter {\n"
            + "    /** Must not be empty: an empty collection cannot be sent in a query or a form, and the server requires the key. The client throws a RangeError for an empty one. */\n"
            + "    Ids: number[];\n    Tags?: number[] | undefined;\n    More?: number[] | null | undefined;\n}",
            File("schema.ts"), StringComparison.Ordinal);
        // Only where the client refuses an empty one.
        Assert.Contains("export interface Lenient {\n    Marked: number[];\n", File("schema.ts"), StringComparison.Ordinal);
        Assert.Contains("print(form: { ids: number[]; tags?: number[] | undefined }, options?: RequestOptions)", File("rest-client.ts"), StringComparison.Ordinal);
        Assert.Contains("plain(params: IdsPlainParams, options?: RequestOptions)", File("rest-client.ts"), StringComparison.Ordinal);
    }

    private const string Script = """
        import { createIdsClient } from "./rest-client";
        import { adapter } from "./recorder";
        import { ok } from "./runtime/http-adapter";

        async function attempt(call: () => Promise<unknown>): Promise<void> {
            try {
                console.log("RESULT " + JSON.stringify(await call()));
            } catch (error) {
                console.log("RESULT " + JSON.stringify(error instanceof RangeError ? "RangeError: " + error.message : String(error)));
            }
        }

        async function main(): Promise<void> {
            const ids = createIdsClient(adapter);
            await attempt(() => ok(ids.find({ Ids: [1, 2] })));
            await attempt(() => ok(ids.find({ Ids: [1], Tags: [], More: [] })));
            await attempt(() => ok(ids.find({ Ids: [] })));
            await attempt(() => ok(ids.print({ ids: [3], tags: [] })));
            await attempt(() => ok(ids.print({ ids: [] })));
            await attempt(() => ok(ids.plain({ ids: [] })));
        }

        void main();
        """;

    [TypeScriptFact]
    public async Task An_Empty_Collection_The_Server_Needs_Is_Refused_Before_The_Request()
    {
        await using var backend = await InlineBackend.HostAsync(Backend);

        var results = await ReplayedResponses.RoundTripAsync(Files.Value, Script, backend.Http);

        Assert.Equal(
            [
                """["[1,2] [] null"]""",
                // Tags keeps its initializer and More is null: an empty one is not sent.
                """["[1] [] null"]""",
                "\"RangeError: The collection 'Ids' must not be empty: a query or a form has no representation for an empty one, and the server refuses a request without it.\"",
                """["[3] []"]""",
                "\"RangeError: The collection 'ids' must not be empty: a query or a form has no representation for an empty one, and the server refuses a request without it.\"",
                // A parameter is an empty collection without its key.
                """["[]"]""",
            ],
            results.Select(r => r.GetRawText()));
    }
}
