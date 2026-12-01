using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #273: two <c>[ProducesResponseType]</c> annotations for one status, and an annotation next to
/// a result of the return type for one status, are two bodies the server may write. The arm keeps
/// both, split by <c>kind</c>; against a hosted backend.
/// </summary>
public sealed class TwoAnnotationsRoundTripTests
{
    private const string Backend = """
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Http.HttpResults;
        using Microsoft.AspNetCore.Mvc;

        namespace Backend;

        public sealed record Shelf(string Label);
        public sealed record Crate(int Count);
        public sealed record Other(string Code);

        public static class Startup
        {
            public static void Configure(Microsoft.Extensions.DependencyInjection.IServiceCollection services)
                => Microsoft.Extensions.DependencyInjection.MvcServiceCollectionExtensions.AddControllers(services);
        }

        [ApiController, Route("api/twice")]
        public class TwiceController : ControllerBase
        {
            [HttpGet("error/{id:int}")]
            [ProducesResponseType(typeof(Shelf), 200)]
            [ProducesResponseType(typeof(Other), 400)]
            [ProducesResponseType(typeof(string), 400)]
            public IActionResult Error(int id) => id switch
            {
                1 => Ok(new Shelf("top")),
                2 => BadRequest(new Other("bad")),
                _ => BadRequest("plain"),
            };

            [HttpGet("success/{id:int}")]
            [ProducesResponseType(typeof(Shelf), 200)]
            [ProducesResponseType(typeof(Crate), 200)]
            public IActionResult Success(int id) => id == 1 ? Ok(new Shelf("top")) : Ok(new Crate(3));

            [HttpGet("own/{id:int}")]
            [ProducesResponseType(typeof(string), 400)]
            public Results<Ok<Shelf>, BadRequest<Other>> Own(int id) => id == 1 ? TypedResults.Ok(new Shelf("top")) : TypedResults.BadRequest(new Other("own"));
        }
        """;

    private const string Script = """
        import { createTwiceClient } from "./rest-client";
        import { adapter } from "./recorder";

        const twice = createTwiceClient(adapter);

        async function main(): Promise<void> {
            for (const id of [1, 2, 3]) console.log("RESULT " + JSON.stringify(await twice.error(id)));
            for (const id of [1, 2]) console.log("RESULT " + JSON.stringify(await twice.success(id)));
            const own = await twice.own(2);
            // Narrowed by the kind, the body has the type of its form.
            if (!own.unexpected && own.status === 400 && own.kind === "Other") console.log("RESULT " + JSON.stringify({ code: own.body.code }));
            else console.log("RESULT " + JSON.stringify(own));
        }

        void main();
        """;

    [TypeScriptFact]
    public async Task Each_Body_Arrives_With_The_Kind_Of_Its_Form()
    {
        var files = RecordedRequests.Generate(InlineBackend.Compile(Backend));
        await using var backend = await InlineBackend.HostAsync(Backend);

        var results = await ReplayedResponses.RoundTripAsync(files, Script, backend.Http);

        Assert.Equal(
            [
                """{"status":200,"body":{"label":"top"}}""",
                """{"status":400,"kind":"Other","body":{"code":"bad"}}""",
                """{"status":400,"kind":"string","body":"plain"}""",
                """{"status":200,"kind":"Shelf","body":{"label":"top"}}""",
                """{"status":200,"kind":"Crate","body":{"count":3}}""",
                """{"code":"own"}""",
            ],
            results.Select(r => r.GetRawText()));
    }

    [Fact]
    public void The_Arms_Have_Both_Forms()
    {
        var restClient = RecordedRequests.Generate(InlineBackend.Compile(Backend)).Single(f => f.RelativePath == "rest-client.ts").Contents;

        Assert.Contains("""{ status: 400; kind: "Other"; body: Other; unexpected?: false } | { status: 400; kind: "string"; body: string; unexpected?: false }""", restClient, StringComparison.Ordinal);
        Assert.Contains("""{ status: 200; kind: "Shelf"; body: Shelf; unexpected?: false } | { status: 200; kind: "Crate"; body: Crate; unexpected?: false }""", restClient, StringComparison.Ordinal);
    }
}
