using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #333: a result type of the backend's own that says its response through
/// <c>IEndpointMetadataProvider.PopulateMetadata</c> is an arm of the operation, as the equivalent
/// <c>[ProducesResponseType&lt;T&gt;]</c> on the action would be; against a hosted backend.
/// </summary>
public sealed class OwnResultMetadataRoundTripTests
{
    private static readonly Lazy<IReadOnlyList<EmittedFile>> Files = new(() => RecordedRequests.Generate(InlineBackend.Compile(OwnResultMetadataBackends.Kiosk), validationArm: true));

    private const string Script = """
        import { createLanternsClient, createShelfClient } from "./rest-client";
        import { adapter } from "./recorder";

        const lanterns = createLanternsClient(adapter);
        const shelf = createShelfClient(adapter);

        async function main(): Promise<void> {
            const short = await lanterns.allot(1, { units: 9 });
            // Narrowed by the status, the body has the type of the arm, its enum included.
            if (!short.unexpected && short.status === 422) {
                const shortfall: "Gone" | "Discontinued" | undefined = short.body?.shortfall;
                console.log("RESULT " + JSON.stringify({ status: short.status, shortfall, detail: short.body?.detail }));
            }
            else console.log("RESULT " + JSON.stringify(short));
            console.log("RESULT " + JSON.stringify(await lanterns.allot(1, { units: 1 })));
            console.log("RESULT " + JSON.stringify(await lanterns.allotOk(1, { units: 1 })));
            // The type's 400 and the 400 of model validation: both arrive in the 400 arm, ProblemDetails | ValidationProblemDetails (#358).
            const own = await lanterns.retitle(1, { name: "" });
            if (!own.unexpected && own.status === 400) console.log("RESULT " + JSON.stringify({ status: own.status, detail: own.body?.detail }));
            else console.log("RESULT " + JSON.stringify(own));
            const refused = await lanterns.retitle(1, {} as { name: string });
            if (!refused.unexpected && refused.status === 400) console.log("RESULT " + JSON.stringify({ status: refused.status, title: refused.body?.title, errors: refused.body?.["errors"] }));
            else console.log("RESULT " + JSON.stringify(refused));
            // The members of a nested Results<…>.
            const nested = await lanterns.allotNested(1, { units: 9 });
            if (!nested.unexpected && nested.status === 422) console.log("RESULT " + JSON.stringify({ status: nested.status, shortfall: nested.body?.shortfall }));
            else console.log("RESULT " + JSON.stringify(nested));
            const missing = await lanterns.allotNested(0, { units: 1 });
            console.log("RESULT " + JSON.stringify({ status: missing.status, unexpected: missing.unexpected === true }));
            // An annotation of the controller for the same status: the type's body arrives in its form.
            const shelved = await shelf.allot(1, { units: 9 });
            if (!shelved.unexpected && shelved.status === 422 && shelved.kind === "ShortageProblem") console.log("RESULT " + JSON.stringify({ status: shelved.status, kind: shelved.kind, shortfall: shelved.body.shortfall }));
            else console.log("RESULT " + JSON.stringify(shelved));
        }

        void main();
        """;

    [TypeScriptFact]
    public async Task The_Responses_Arrive_In_Their_Typed_Arms()
    {
        await using var backend = await InlineBackend.HostAsync(OwnResultMetadataBackends.Kiosk);

        var results = await ReplayedResponses.RoundTripAsync(Files.Value, Script, backend.Http);

        Assert.Equal(
            [
                """{"status":422,"shortfall":"Gone","detail":"Too few"}""",
                """{"status":200,"body":{"id":1,"name":"Lantern"}}""",
                """{"status":200,"body":{"id":1,"name":"Lantern"}}""",
                """{"status":400,"detail":"No name"}""",
                """{"status":400,"title":"One or more validation errors occurred.","errors":{"Name":["The Name field is required."]}}""",
                """{"status":422,"shortfall":"Gone"}""",
                """{"status":404,"unexpected":false}""",
                """{"status":422,"kind":"ShortageProblem","shortfall":"Gone"}""",
            ],
            results.Select(r => r.GetRawText()));
    }

    [Fact]
    public void The_Signature_Has_The_Arm_Of_The_Equivalent_Annotation()
    {
        var restClient = Files.Value.Single(f => f.RelativePath == "rest-client.ts").Contents;
        var schema = Files.Value.Single(f => f.RelativePath == "schema.ts").Contents;

        const string Allot = "(id: number, body: AllotRequest, options?: RequestOptions): Promise<ApiResponse<200, Lantern> | ApiResponseOptionalBody<400, ValidationProblemDetails> | ApiResponseOptionalBody<422, ShortageProblem> | UnexpectedResponse>;";
        Assert.Contains("    allot" + Allot, restClient, StringComparison.Ordinal);
        Assert.Contains("    allotAnnotated" + Allot, restClient, StringComparison.Ordinal);
        Assert.Contains("    allotTask" + Allot, restClient, StringComparison.Ordinal);
        Assert.Contains("    allotValueTask" + Allot, restClient, StringComparison.Ordinal);
        Assert.Contains("    allotOk" + Allot, restClient, StringComparison.Ordinal);
        Assert.Contains("    allotBase" + Allot, restClient, StringComparison.Ordinal);
        Assert.Contains("    allotPartial" + Allot, restClient, StringComparison.Ordinal);
        Assert.Contains("    allotNested(id: number, body: AllotRequest, options?: RequestOptions): Promise<ApiResponse<200, Lantern> | ApiResponseOptionalBody<400, ValidationProblemDetails> | ApiResponseOptionalBody<404, ProblemDetails> | ApiResponseOptionalBody<422, ShortageProblem> | UnexpectedResponse>;", restClient, StringComparison.Ordinal);
        Assert.Contains("    allot(id: number, body: AllotRequest, options?: RequestOptions): Promise<ApiResponse<200, Lantern> | ApiResponseOptionalBody<400, ValidationProblemDetails> | ApiResponseWithKind<422, \"ShortageProblem\", ShortageProblem> | ApiResponseWithKind<422, \"Refusal\", Refusal> | ApiResponseWithoutKind<422> | UnexpectedResponse>;", restClient, StringComparison.Ordinal);
        Assert.Contains("    retitle(id: number, body: LanternDraft, options?: RequestOptions): Promise<ApiResponse<200, Lantern> | ApiResponseOptionalBody<400, ProblemDetails | ValidationProblemDetails> | UnexpectedResponse>;", restClient, StringComparison.Ordinal);
        Assert.Contains("export interface ShortageProblem {", schema, StringComparison.Ordinal);
        Assert.Contains("export type ShortageKind = \"Gone\" | \"Discontinued\";", schema, StringComparison.Ordinal);
    }
}
