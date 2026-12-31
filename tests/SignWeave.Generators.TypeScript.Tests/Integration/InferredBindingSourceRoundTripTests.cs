using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #172: the generated TypeScript client sends a parameter where <c>[ApiController]</c> reads
/// it: a complex type as the body, also when its name is in the route. The backend is
/// <see cref="InlineBackends.InferredBinding"/>; what the framework does is pinned by the test
/// of the same name in the .NET generator's tests.
/// </summary>
public sealed class InferredBindingSourceRoundTripTests
{
    // The backend writes its enum as a number, which schema.ts declares as a `const enum`; the
    // compiler refuses that under erasableSyntaxOnly, which is not what these tests are about,
    // so the enum is made an ambient declaration here.
    private static readonly Lazy<IReadOnlyList<EmittedFile>> Files = new(() => RecordedRequests.Generate(InlineBackend.Compile(InlineBackends.InferredBinding))
        .Select(file => new EmittedFile(file.RelativePath, file.Contents.Replace("export const enum", "export declare const enum")))
        .ToList());

    private const string Script = """
        import { createThingsClient } from "./rest-client";
        import { adapter } from "./recorder";
        import { Kind } from "./schema";

        async function main(): Promise<void> {
            const things = createThingsClient(adapter);
            await things.named({ Id: 7 });
            await things.gone({ Id: 7 });
            await things.save(4, { Id: 7 });
            await things.byKind(Kind.Two);
            await things.postKind({ kind: Kind.Two });
            await things.byTag("a b");
            await things.postTag({ tag: "a b" });
            await things.byCode("abc");
            await things.postCode({ code: "abc" });
            await things.byColour("red");
            await things.postColour({ colour: "red" });
        }

        void main();
        """;

    [TypeScriptFact]
    public async Task The_Client_Sends_A_Complex_Parameter_As_The_Body()
    {
        var requests = RecordedRequests.Record(Files.Value, Script);
        await using var backend = await InlineBackend.HostAsync(InlineBackends.InferredBinding);

        var answers = new List<string>();
        foreach (var request in requests)
            answers.Add($"{request.Method} {request.Url} {request.Body} → {await backend.SendAsync(request.Method, request.Url, request.Body)}");

        Assert.Equal(
            [
                // The placeholder nothing fills is sent as written, which the route still matches.
                "POST /api/named/%7Bitem%7D {\"Id\":7} → 200 [\"Named 7\"]",
                "DELETE /api/gone {\"Id\":7} → 200 [\"Gone 7\"]",
                "POST /api/save/4 {\"Id\":7} → 200 [\"Save 4 7\"]",
                // An enum is no complex type: the route, else the query. TypeScript holds its number.
                "GET /api/kind/1  → 200 [\"ByKind Two\"]",
                "POST /api/kind?kind=1  → 200 [\"PostKind Two\"]",
                // Nor is a type the backend parses from one text: the caller passes the text.
                "GET /api/tag/a%20b  → 200 [\"ByTag a b\"]",
                "POST /api/tag?tag=a+b  → 200 [\"PostTag a b\"]",
                "GET /api/code/abc  → 200 [\"ByCode abc\"]",
                "POST /api/code?code=abc  → 200 [\"PostCode abc\"]",
                "GET /api/colour/red  → 200 [\"ByColour red\"]",
                "POST /api/colour?colour=red  → 200 [\"PostColour red\"]",
            ],
            answers);
    }

    [Fact]
    public void An_Operation_That_Needs_A_Body_On_Get_Is_Left_Out()
    {
        // fetch refuses a body on GET (the recorder builds a real Request and would throw), so
        // the client has no method for such an action, inferred or with [FromBody].
        var client = Files.Value.First(f => f.RelativePath == "rest-client.ts").Contents;

        Assert.DoesNotContain("search(", client);
        Assert.DoesNotContain("many(", client);
        Assert.DoesNotContain("explicit(", client);
        Assert.Contains("gone(body: Item", client);
    }

    [Fact]
    public void A_Type_The_Backend_Parses_From_Text_Is_A_String()
    {
        var client = Files.Value.First(f => f.RelativePath == "rest-client.ts").Contents;

        Assert.Contains("byTag(tag: string, options?: RequestOptions)", client);
        Assert.Contains("postCode(params: ThingsPostCodeParams, options?: RequestOptions)", client);
        Assert.Contains("byColour(colour: string, options?: RequestOptions)", client);
    }
}
