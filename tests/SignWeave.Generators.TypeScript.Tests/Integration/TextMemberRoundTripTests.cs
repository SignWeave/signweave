using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #315: the members of a query object or a form object whose type parses itself, which the
/// client sends as their text. A member that earlier versions did not send is optional, so every
/// call that type-checked before still does and sends what it sent. Only a member the server
/// demands is required: the server refused every call without it.
/// What the framework does is pinned by <c>NestedMemberBindingTests</c> in the .NET generator's tests.
/// </summary>
public sealed class TextMemberRoundTripTests
{
    private static readonly Lazy<IReadOnlyList<EmittedFile>> Files = new(() => RecordedRequests.Generate(InlineBackend.Compile(InlineBackends.TextMembers)));

    private static string File(string path) => Files.Value.First(f => f.RelativePath == path).Contents;

    private const string Script = """
        import { createTextClient } from "./rest-client";
        import { adapter } from "./recorder";
        import { ok } from "./runtime/http-adapter";

        // Calls written for the client that earlier versions generated.
        async function earlier(): Promise<void> {
            const text = createTextClient(adapter);
            const query = { Page: 2 };
            console.log("RESULT " + JSON.stringify([text.find.url(query), await ok(text.find(query))]));
            const positional = { Page: 1, Size: 20 };
            console.log("RESULT " + JSON.stringify([text.findPositional.url(positional), await ok(text.findPositional(positional))]));
            console.log("RESULT " + JSON.stringify(await ok(text.save({ s: "1-2", list: ["3-4"], note: "n" }))));
        }

        async function texts(): Promise<void> {
            const text = createTextClient(adapter);
            const query = { Page: 2, S: "1-2", P: "3-4", L: "x", In: { S: "5-6" }, List: ["7-8", "9-10"], Array: ["11-12"] };
            console.log("RESULT " + JSON.stringify([text.find.url(query), await ok(text.find(query))]));
            const maps = { Values: { a: "1-2" }, Keys: { "3-4": "b" } };
            console.log("RESULT " + JSON.stringify([text.findMaps.url(maps), await ok(text.findMaps(maps))]));
            const demands = { Bound: "1-2", Marked: "3-4", Plain: "5-6", Free: "7-8" };
            console.log("RESULT " + JSON.stringify([text.findDemands.url(demands), await ok(text.findDemands(demands))]));
            const positional = { Page: 1, S: "2-3" };
            console.log("RESULT " + JSON.stringify([text.findPositional.url(positional), await ok(text.findPositional(positional))]));
            console.log("RESULT " + JSON.stringify(await ok(text.save({ s: "1-2", list: ["3-4", "5-6"], note: "n", in: { S: "7-8" } }))));
            // A JSON body as well: the query parameter's type has the texts, the record the objects.
            const mixed = { S: "1-2", List: ["3-4"], Map: { a: "5-6" } };
            console.log("RESULT " + JSON.stringify([text.findMixed.url(mixed), await ok(text.findMixed(mixed))]));
            console.log("RESULT " + JSON.stringify(await ok(text.saveMixed({ S: { From: 7, To: 8 }, List: [{ From: 9, To: 10 }], Map: null }))));
        }
        """;

    /// <summary>The script that runs one of its functions; the other is only named, which a strict compiler wants.</summary>
    private static string Run(string function) => Script + "\nvoid [earlier, texts];\nvoid " + function + "();\n";

    [TypeScriptFact]
    public async Task A_Call_Written_For_An_Earlier_Version_Type_Checks_And_Sends_What_It_Sent()
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.TextMembers);

        var results = await ReplayedResponses.RoundTripAsync(Files.Value, Run("earlier"), backend.Http);

        var actual = string.Join("\n", results.Select(r => r.GetRawText()));
        Assert.True(actual == """
            ["/api/text/query?Page=2",["2 null 0~0 null null () () 0~0"]]
            ["/api/text/positional?Page=1&Size=20",["1 null 20"]]
            ["1~2 (3~4) null n"]
            """, actual);
    }

    [TypeScriptFact]
    public async Task A_Type_That_Parses_Itself_Is_Sent_As_Its_Text_And_Arrives()
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.TextMembers);

        var results = await ReplayedResponses.RoundTripAsync(Files.Value, Run("texts"), backend.Http);

        // A list and an array repeat the key; a dictionary is sent as numbered pairs, its keys and
        // its values as text. A member without a setter is not sent: model binding does not set it.
        var actual = string.Join("\n", results.Select(r => r.GetRawText()));
        Assert.True(actual == """
            ["/api/text/query?Page=2&S=1-2&P=3-4&L=x&In.S=5-6&List=7-8&List=9-10&Array=11-12",["2 1~2 3~4 x 5~6 (7~8,9~10) (11~12) 0~0"]]
            ["/api/text/maps?Values%5B0%5D.Key=a&Values%5B0%5D.Value=1-2&Keys%5B0%5D.Key=3-4&Keys%5B0%5D.Value=b",["(a=1~2) (3~4=b)"]]
            ["/api/text/demands?Bound=1-2&Marked=3-4&Plain=5-6&Free=7-8",["1~2 3~4 5~6 7~8 null"]]
            ["/api/text/positional?Page=1&S=2-3",["1 2~3 10"]]
            ["1~2 (3~4,5~6) 7~8 n"]
            ["/api/text/mixed?S=1-2&List=3-4&Map%5B0%5D.Key=a&Map%5B0%5D.Value=5-6",["1~2 (3~4) (a=5~6)"]]
            ["7~8 (9~10) ()"]
            """, actual);
    }

    [Fact]
    public void A_New_Member_Is_Optional_And_A_Demanded_One_Required()
    {
        var schema = File("schema.ts");
        var rest = File("rest-client.ts");

        Assert.Contains("export interface Query {\n    Page?: number | undefined;\n    S?: string | null | undefined;\n    P?: string | undefined;\n    L?: string | null | undefined;\n    In?: Inner | undefined;\n    List?: string[] | null | undefined;\n    Array?: string[] | null | undefined;\n}", schema, StringComparison.Ordinal);
        Assert.Contains("export interface Maps {\n    Values?: { [key: string]: string } | null | undefined;\n    Keys?: { [key: string]: string } | null | undefined;\n}", schema, StringComparison.Ordinal);
        // The server refuses a request without these: [BindRequired], [Required], and a reference
        // that may not be null and has no initializer.
        Assert.Contains("export interface Demands {\n    Bound: string;\n    Marked: string;\n    Plain: string;\n    Free?: string | null | undefined;\n    Name?: string | null | undefined;\n}", schema, StringComparison.Ordinal);
        Assert.Contains("async save(form: { s?: string | null | undefined; list?: string[] | null | undefined; note?: string | null | undefined; in?: Inner | undefined }",
            rest, StringComparison.Ordinal);
    }
}
