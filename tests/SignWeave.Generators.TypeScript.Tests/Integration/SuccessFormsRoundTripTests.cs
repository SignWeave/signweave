using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #269, ADR 0038 (addendum): a method whose success side has several forms returns a result,
/// against a hosted backend (<see cref="InlineBackends.SuccessForms"/>). The forms carry their kind
/// where a client tells them apart, and are a union where it cannot.
/// </summary>
public sealed class SuccessFormsRoundTripTests
{
    private const string CatchAll = " | UnexpectedResponse>;";

    private static readonly Lazy<string> Client = new(() => RecordedRequests.Generate(InlineBackend.Compile(InlineBackends.SuccessForms))
        .Single(f => f.RelativePath == "rest-client.ts").Contents);

    [Fact]
    public void Forms_A_Client_Tells_Apart_Are_A_Result_Split_By_Kind()
        => Assert.Contains(
            "get(id: number, options?: RequestOptions): Promise<ApiResponseWithKind<200, \"Shelf\", Shelf> | ApiResponseWithKind<200, \"Crate\", Crate>" + CatchAll,
            Client.Value, StringComparison.Ordinal);

    [Fact]
    public void Forms_A_Client_Cannot_Tell_Apart_Are_A_Result_With_A_Union()
        => Assert.Contains(
            "vague(id: number, options?: RequestOptions): Promise<ApiResponse<200, Loose | Vague>" + CatchAll,
            Client.Value, StringComparison.Ordinal);

    [Fact]
    public void Two_Success_Statuses_With_Bodies_Of_Their_Own_Are_A_Result()
        => Assert.Contains(
            "store(id: number, options?: RequestOptions): Promise<ApiResponse<200, Shelf> | ApiResponse<201, Crate>" + CatchAll,
            Client.Value, StringComparison.Ordinal);

    [Fact]
    public void Forms_That_May_Be_Null_Have_A_Member_Without_A_Kind_For_Null()
        => Assert.Contains(
            "maybe(id: number, options?: RequestOptions): Promise<ApiResponseWithKind<200, \"Shelf\", Shelf> | ApiResponseWithKind<200, \"Crate\", Crate> | ApiResponseNullWithoutKind<200>" + CatchAll,
            Client.Value, StringComparison.Ordinal);

    [Fact]
    public void One_Success_Form_Is_One_Arm_With_Its_Body()
        => Assert.Contains("one(options?: RequestOptions): Promise<ApiResponse<200, Shelf> | UnexpectedResponse>;", Client.Value, StringComparison.Ordinal);

    [Fact]
    public void A_File_Next_To_A_Json_Body_Is_An_Arm_With_The_File()
    {
        // As before #269: the file form is the form of its arm, read as a file. Since #292 that
        // arm is in a result, like every arm.
        Assert.Contains("download(options?: RequestOptions): Promise<ApiResponse<200, FileResponse> | UnexpectedResponse>;", Client.Value, StringComparison.Ordinal);
        Assert.Contains(
            "                case 200: return { status: 200, body: fileResponse(response) };\n                default: return readUnexpected(response);\n",
            Client.Value, StringComparison.Ordinal);
    }

    private const string Script = """
        import { createStockClient } from "./rest-client";
        import { adapter } from "./recorder";
        import { ok } from "./runtime/http-adapter";

        const stock = createStockClient(adapter);

        async function main(): Promise<void> {
            for (const id of [1, 2]) {
                const r = await stock.get(id);
                // Narrowed by the kind, a body has the type of its form.
                if (!r.unexpected && r.kind === "Shelf") console.log("RESULT " + JSON.stringify({ shelf: r.body.label }));
                else if (!r.unexpected && r.kind === "Crate") console.log("RESULT " + JSON.stringify({ crate: r.body.count }));
                else console.log("RESULT " + JSON.stringify(r));
            }
            for (const id of [1, 2]) console.log("RESULT " + JSON.stringify(await stock.vague(id)));
            for (const id of [1, 2]) console.log("RESULT " + JSON.stringify(await stock.store(id)));
            for (const id of [1, 2, 3]) {
                const r = await stock.maybe(id);
                if (!r.unexpected && r.kind === undefined) {
                    const none: null = r.body;
                    console.log("RESULT " + JSON.stringify({ none }));
                }
                else console.log("RESULT " + JSON.stringify(r));
            }
            console.log("RESULT " + JSON.stringify(await ok(stock.one())));
        }

        void main();
        """;

    [TypeScriptFact]
    public async Task Each_Form_Arrives_In_Its_Arm()
    {
        var files = RecordedRequests.Generate(InlineBackend.Compile(InlineBackends.SuccessForms));
        await using var backend = await InlineBackend.HostAsync(InlineBackends.SuccessForms);

        var results = await ReplayedResponses.RoundTripAsync(files, Script, backend.Http);

        Assert.Equal(
            [
                """{"shelf":"top"}""",
                """{"crate":3}""",
                // Not told apart: a union, without a kind (SW2004).
                """{"status":200,"body":{"note":"n"}}""",
                """{"status":200,"body":{"hint":"h"}}""",
                """{"status":200,"body":{"label":"top"}}""",
                """{"status":201,"body":{"count":3}}""",
                """{"status":200,"kind":"Shelf","body":{"label":"top"}}""",
                """{"status":200,"kind":"Crate","body":{"count":3}}""",
                // The server answers a null value of Ok<T> with an empty body.
                """{"none":null}""",
                """{"label":"one"}""",
            ],
            results.Select(r => r.GetRawText()));
    }
}
