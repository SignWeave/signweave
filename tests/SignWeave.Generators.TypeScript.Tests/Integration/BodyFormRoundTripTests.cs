using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #269: success bodies a client tells apart, against a hosted backend: each with the kind of
/// its form, by the JSON kind and by a member one form always writes.
/// </summary>
public sealed class BodyFormRoundTripTests
{
    private const string Backend = """
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Http.HttpResults;
        using Microsoft.AspNetCore.Mvc;

        namespace Backend;

        public sealed record Shelf(string Label);
        public sealed record Crate(int Count);

        public static class Startup
        {
            public static void Configure(Microsoft.Extensions.DependencyInjection.IServiceCollection services)
                => Microsoft.Extensions.DependencyInjection.MvcServiceCollectionExtensions.AddControllers(services);
        }

        [ApiController, Route("api/forms")]
        public class FormsController : ControllerBase
        {
            [HttpGet("{id:int}")]
            public Results<Ok<Shelf>, Ok<Crate>, Ok<int[]>, NotFound> Get(int id) => id switch
            {
                1 => TypedResults.Ok(new Shelf("top")),
                2 => TypedResults.Ok(new Crate(3)),
                3 => TypedResults.Ok(new[] { 4, 5 }),
                _ => TypedResults.NotFound(),
            };

            [HttpGet("values/{id:int}")]
            public Results<Ok<Alert>, Ok<Step>, NotFound> Values(int id) => id switch
            {
                1 => TypedResults.Ok(new Alert(Severity.High, "high")),
                2 => TypedResults.Ok(new Step(Phase.End, "end")),
                3 => TypedResults.Ok(new Alert(default, "zero")),
                _ => TypedResults.NotFound(),
            };

            [HttpGet("default/{id:int}")]
            public Results<Ok<Marked>, Ok<Loose>, NotFound, JsonHttpResult<Dictionary<string, int>>> Default(int id) => id switch
            {
                1 => TypedResults.Ok(new Marked("m")),
                2 => TypedResults.Ok(new Loose("n")),
                3 => TypedResults.Json(new Dictionary<string, int> { ["detail"] = 1 }, statusCode: 200),
                _ => TypedResults.NotFound(),
            };

            [HttpGet("derived/{id:int}")]
            public Results<Ok<Rack>, Ok<Bin>, NotFound> Derived(int id) => id switch
            {
                1 => TypedResults.Ok(new Rack("top")),
                2 => TypedResults.Ok<Bin>(new BinPlus(3, "top")),
                _ => TypedResults.NotFound(),
            };

            [HttpGet("plain/{id:int}")]
            public Results<Ok<Tray>, Ok<Pallet>, NotFound> Plain(int id) => id switch
            {
                1 => TypedResults.Ok(new Tray("top")),
                2 => TypedResults.Ok(new Pallet(3)),
                _ => TypedResults.NotFound(),
            };

            [HttpGet("mixed/{id:int}")]
            public Results<Ok<Bin>, Ok<Tray>, NotFound> Mixed(int id) => id switch
            {
                1 => TypedResults.Ok(new Tray("top")),
                2 => TypedResults.Ok<Bin>(new BinPlus(3, "top")),
                _ => TypedResults.NotFound(),
            };
        }

        public enum Severity { Low = 1, High = 2 }
        public enum Phase { Start = 10, End = 11 }
        public sealed record Alert(Severity Level, string Text);
        public sealed record Step(Phase Level, string Name);
        public sealed record Marked(string Code);
        public sealed record Loose(string? Note);
        public record Rack(string Label);
        public record Bin(int Count);
        public sealed record BinPlus(int Count, string Label) : Bin(Count);
        public sealed record RackPlus(string Label, int Count) : Rack(Label);
        public record Tray(string Label);
        public record Pallet(int Count);
        """;

    private const string MoreScript = """
        import { createFormsClient } from "./rest-client";
        import { adapter } from "./recorder";

        const forms = createFormsClient(adapter);

        async function main(): Promise<void> {
            for (const id of [1, 2, 3]) console.log("RESULT " + JSON.stringify(await forms.values(id)));
            for (const id of [1, 2, 3]) console.log("RESULT " + JSON.stringify(await forms.default(id)));
            for (const id of [1, 2]) console.log("RESULT " + JSON.stringify(await forms.derived(id)));
            for (const id of [1, 2]) console.log("RESULT " + JSON.stringify(await forms.plain(id)));
            for (const id of [1, 2]) console.log("RESULT " + JSON.stringify(await forms.mixed(id)));
        }

        void main();
        """;

    [TypeScriptFact]
    public async Task Values_The_Default_Form_And_Types_With_And_Without_Derived_Types()
    {
        var files = RecordedRequests.Generate(InlineBackend.Compile(Backend));
        await using var backend = await InlineBackend.HostAsync(Backend);

        var results = await ReplayedResponses.RoundTripAsync(files, MoreScript, backend.Http);

        Assert.Equal(
            [
                // By values; 0 is in neither set, so it is none of the forms.
                """{"status":200,"kind":"Alert","body":{"level":2,"text":"high"}}""",
                """{"status":200,"kind":"Step","body":{"level":11,"name":"end"}}""",
                """{"status":200,"body":"{\"level\":0,\"text\":\"zero\"}","json":{"level":0,"text":"zero"},"unexpected":true}""",
                // The default form takes what no test takes.
                """{"status":200,"kind":"Marked","body":{"code":"m"}}""",
                """{"status":200,"kind":"Loose","body":{"note":"n"}}""",
                """{"status":200,"kind":"Loose","body":{"detail":1}}""",
                // Types with derived types: a union, without a kind (SW2004). A RackPlus would
                // have the count of a Bin, and a BinPlus has the label of a Rack.
                """{"status":200,"body":{"label":"top"}}""",
                """{"status":200,"body":{"label":"top","count":3}}""",
                // Records that are not sealed, without derived types, are told apart.
                """{"status":200,"kind":"Tray","body":{"label":"top"}}""",
                """{"status":200,"kind":"Pallet","body":{"count":3}}""",
                // A Bin, which has a derived type, next to a Tray, which has none: tested first by
                // its count, which no Tray has; the derived BinPlus arrives as a Bin.
                """{"status":200,"kind":"Tray","body":{"label":"top"}}""",
                """{"status":200,"kind":"Bin","body":{"label":"top","count":3}}""",
            ],
            results.Select(r => r.GetRawText()));
    }

    private const string Script = """
        import { createFormsClient } from "./rest-client";
        import { adapter } from "./recorder";

        const forms = createFormsClient(adapter);

        async function main(): Promise<void> {
            for (const id of [1, 2, 3, 9]) {
                const r = await forms.get(id);
                // Narrowed by the kind, a body has the type of its form.
                if (!r.unexpected && r.status === 200 && r.kind === "Shelf") console.log("RESULT " + JSON.stringify({ shelf: r.body.label }));
                else console.log("RESULT " + JSON.stringify(r));
            }
        }

        void main();
        """;

    [TypeScriptFact]
    public async Task Each_Success_Body_Arrives_With_The_Kind_Of_Its_Form()
    {
        var files = RecordedRequests.Generate(InlineBackend.Compile(Backend));
        await using var backend = await InlineBackend.HostAsync(Backend);

        Assert.Contains(
            "get(id: number, options?: RequestOptions): Promise<{ status: 200; kind: \"number[]\"; body: number[]; unexpected?: false } | { status: 200; kind: \"Shelf\"; body: Shelf; unexpected?: false } | { status: 200; kind: \"Crate\"; body: Crate; unexpected?: false } | { status: 404; unexpected?: false } | { status: number; body: string; json?: unknown; unexpected: true }>;",
            files.Single(f => f.RelativePath == "rest-client.ts").Contents, StringComparison.Ordinal);

        var results = await ReplayedResponses.RoundTripAsync(files, Script, backend.Http);

        Assert.Equal(
            [
                """{"shelf":"top"}""",
                """{"status":200,"kind":"Crate","body":{"count":3}}""",
                """{"status":200,"kind":"number[]","body":[4,5]}""",
                """{"status":404}""",
            ],
            results.Select(r => r.GetRawText()));
    }
}
