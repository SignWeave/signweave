using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #302: a class derived from a collection (<c>Tags : List&lt;string&gt;</c>) as a query parameter
/// or a form field is an array of its elements in the client, sent as repeated keys, which model
/// binding reads as that collection. Before, generating such a client failed. As a member of a
/// query object it is left out with <c>SW2007</c>, as a class derived from a dictionary is (#290).
/// What the framework does is pinned by <c>CollectionClassBindingTests</c> in the .NET generator's
/// tests.
/// </summary>
public sealed class CollectionClassRoundTripTests
{
    private const string Backend = """
        using System.Collections;
        using System.Collections.ObjectModel;
        using Microsoft.AspNetCore.Mvc;

        namespace Backend;

        public sealed class Tags : List<string> { public int Extra { get; set; } = 5; }
        public sealed class IdSet : HashSet<int> { }
        public sealed class Nums : Collection<int> { }
        public sealed class Filter { public Tags? Tags { get; set; } public int Max { get; set; } }
        public sealed class Upload { public Tags? Tags { get; set; } public IdSet? Ids { get; set; } public int Max { get; set; } }

        public static class Show
        {
            public static string Of(IEnumerable? values) => values is null ? "null" : "[" + string.Join(" ", values.Cast<object>()) + "]";
        }

        [ApiController, Route("api/sets")]
        public class SetsController : ControllerBase
        {
            [HttpGet("tags")] public string[] QueryTags([FromQuery] Tags tags) => [$"{Show.Of(tags)} {tags.Extra}"];
            [HttpGet("ids")] public string[] QueryIds([FromQuery] IdSet? ids, [FromQuery] Nums? nums) => [$"{Show.Of(ids)} {Show.Of(nums)}"];
            [HttpGet("filter")] public string[] Find([FromQuery] Filter filter) => [$"{Show.Of(filter.Tags)} {filter.Max}"];
            [HttpPost("tags")] public string[] PostTags([FromForm] Tags tags) => [$"{Show.Of(tags)} {tags.Extra}"];
            [HttpPost("upload")] public string[] Save([FromForm] Upload upload) => [$"{Show.Of(upload.Tags)} {Show.Of(upload.Ids)} {upload.Max}"];
        }
        """;

    private static readonly Lazy<IReadOnlyList<EmittedFile>> Files = new(() => RecordedRequests.Generate(InlineBackend.Compile(Backend)));

    private const string Script = """
        import { createSetsClient } from "./rest-client";
        import { adapter } from "./recorder";
        import { ok } from "./runtime/http-adapter";

        async function main(): Promise<void> {
            const sets = createSetsClient(adapter);
            console.log("RESULT " + JSON.stringify([sets.queryTags.url({ tags: ["a", "b"] }), await ok(sets.queryTags({ tags: ["a", "b"] }))]));
            console.log("RESULT " + JSON.stringify(await ok(sets.queryIds({ ids: [1, 2], nums: [3] }))));
            console.log("RESULT " + JSON.stringify(await ok(sets.find({ Max: 9 }))));
            console.log("RESULT " + JSON.stringify(await ok(sets.postTags({ tags: ["a", "b"] }))));
            console.log("RESULT " + JSON.stringify(await ok(sets.save({ tags: ["a"], ids: [1, 2], max: 3 }))));
        }

        void main();
        """;

    [TypeScriptFact]
    public async Task A_Class_Derived_From_A_Collection_Is_Sent_As_Repeated_Keys()
    {
        await using var backend = await InlineBackend.HostAsync(Backend);

        var results = await ReplayedResponses.RoundTripAsync(Files.Value, Script, backend.Http);

        // Extra is no part of the request: the server never reads it, and keeps its own value.
        // The query object's type has no Tags, which the client does not send.
        Assert.Equal(
            """
            ["/api/sets/tags?tags=a&tags=b",["[a b] 5"]]
            ["[1 2] [3]"]
            ["null 9"]
            ["[a b] 5"]
            ["[a] [1 2] 3"]
            """,
            string.Join("\n", results.Select(r => r.GetRawText())));
    }
}
