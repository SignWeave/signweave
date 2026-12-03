using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #293, ADR 0042, for the TypeScript family: a class of the backend's that derives from a
/// collection is an array or a record of its values, not an interface with its own properties.
/// What the serializer does is pinned by the test of the same name in the .NET generator's tests.
/// </summary>
public sealed class CollectionClassJsonRoundTripTests
{
    private const string Backend = """
        using System.Collections.ObjectModel;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.Extensions.DependencyInjection;

        namespace Backend;

        public static class Startup
        {
            public static void Configure(IServiceCollection services) => services.AddControllers();
        }

        public sealed record Item(int Id);
        public sealed class Tags : List<string> { public int Extra { get; set; } }
        public sealed class Page<T> : List<T> { public int Total { get; set; } }
        public sealed class Items : Collection<Item>;
        public sealed class Lookup : Dictionary<string, int> { public int Extra { get; set; } }

        public sealed record Sent(Tags Tags, Page<Item> Page, Items Items, Lookup Lookup);

        [ApiController, Route("api/sent")]
        public class SentController : ControllerBase
        {
            [HttpGet] public Sent Get() => new(
                new Tags { "a", "b" },
                new Page<Item> { new Item(1), new Item(2) },
                new Items { new Item(3) },
                new Lookup { ["x"] = 1 });

            [HttpPost] public string[] Echo(Sent sent) =>
                [$"{string.Join(",", sent.Tags)} {string.Join(",", sent.Page.Select(i => i.Id))} {string.Join(",", sent.Items.Select(i => i.Id))} "
                + string.Join(",", sent.Lookup.Select(p => $"{p.Key}={p.Value}"))];
        }
        """;

    private static readonly Lazy<IReadOnlyList<EmittedFile>> Files = new(() => RecordedRequests.Generate(InlineBackend.Compile(Backend)));

    [Fact]
    public void A_Collection_Class_Is_An_Array_Or_A_Record()
    {
        var schema = Files.Value.Single(f => f.RelativePath == "schema.ts").Contents;

        Assert.Contains(
            "export interface Sent {\n    tags: string[];\n    page: Item[];\n    items: Item[];\n    lookup: { [key: string]: number };\n}\n",
            schema,
            StringComparison.Ordinal);
        Assert.DoesNotContain("interface Tags", schema, StringComparison.Ordinal);
        Assert.DoesNotContain("interface Page", schema, StringComparison.Ordinal);
        Assert.DoesNotContain("extra", schema, StringComparison.Ordinal);
    }

    private const string Script = """
        import { createSentClient } from "./rest-client";
        import { adapter } from "./recorder";
        import { ok } from "./runtime/http-adapter";
        import type { Sent } from "./schema";

        async function main(): Promise<void> {
            const sent = createSentClient(adapter);
            const received: Sent = await ok(sent.get());
            console.log("RESULT " + JSON.stringify(received));
            console.log("RESULT " + JSON.stringify(await ok(sent.echo({ tags: ["c"], page: [{ id: 4 }], items: [], lookup: { y: 2 } }))));
        }

        void main();
        """;

    [TypeScriptFact]
    public async Task The_Client_Reads_And_Sends_What_The_Backend_Writes_And_Reads()
    {
        await using var backend = await InlineBackend.HostAsync(Backend);

        var results = await ReplayedResponses.RoundTripAsync(Files.Value, Script, backend.Http);

        Assert.Equal(
            [
                """{"tags":["a","b"],"page":[{"id":1},{"id":2}],"items":[{"id":3}],"lookup":{"x":1}}""",
                """["c 4  y=2"]""",
            ],
            results.Select(r => r.GetRawText()));
    }
}
