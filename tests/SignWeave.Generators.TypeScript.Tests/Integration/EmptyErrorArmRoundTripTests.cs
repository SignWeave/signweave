using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #334: an action that answers one error status empty and with a body something else types.
/// Status code pages with <c>AddProblemDetails()</c> fill the empty answer with a
/// <c>ProblemDetails</c>, so the arm has it next to the typed body; against a hosted backend.
/// </summary>
public sealed class EmptyErrorArmRoundTripTests
{
    private static readonly Lazy<IReadOnlyList<EmittedFile>> Files = new(() =>
        RecordedRequests.Generate(InlineBackend.Compile(EmptyErrorArmBackends.Kiosk(EmptyErrorArmBackends.PagesWithProblemDetails))));

    private const string Script = """
        import { createLanternsClient, createLedgerClient, createShelfClient, createVaultClient } from "./rest-client";
        import { adapter } from "./recorder";

        const lanterns = createLanternsClient(adapter);
        const shelf = createShelfClient(adapter);
        const vault = createVaultClient(adapter);
        const ledger = createLedgerClient(adapter);

        type Answer = { status: number; kind?: string | undefined; body?: unknown; unexpected?: boolean | undefined };

        // What arrived: the kind, and the title of a problem or the flavor of a denial.
        function describe(r: Answer): string {
            const body = r.body as { title?: string; flavor?: string } | undefined;
            return JSON.stringify({ status: r.status, kind: r.kind, title: body?.title, flavor: body?.flavor, unexpected: r.unexpected === true });
        }

        async function main(): Promise<void> {
            for (const id of [0, 1]) {
                const r = await lanterns.unlockJson(id);
                // Narrowed by the kind, each body has its own type.
                if (!r.unexpected && r.status === 401 && r.kind === "DenialProblem") {
                    const flavor: string = r.body.flavor;
                    console.log("RESULT " + JSON.stringify({ status: r.status, kind: r.kind, flavor }));
                } else if (!r.unexpected && r.status === 401 && r.kind === "ProblemDetails") {
                    const title: string | null | undefined = r.body.title;
                    console.log("RESULT " + JSON.stringify({ status: r.status, kind: r.kind, title }));
                } else console.log("RESULT " + describe(r));
            }
            for (const id of [0, 1]) console.log("RESULT " + describe(await lanterns.get(id)));
            for (const id of [0, 1]) console.log("RESULT " + describe(await shelf.get(id)));
            for (const id of [0, 1]) console.log("RESULT " + describe(await vault.findLantern(id)));
            for (const id of [0, 1]) console.log("RESULT " + describe(await lanterns.pass(id)));
            // Not told apart: the union.
            for (const id of [0, 1]) console.log("RESULT " + describe(await lanterns.refuse(id)));
            for (const id of [0, 1]) console.log("RESULT " + describe(await lanterns.unlock(id)));
            // Both answers as members of the return type.
            for (const id of [0, 1]) console.log("RESULT " + describe(await ledger.get(id)));
            for (const id of [0, 1]) console.log("RESULT " + describe(await ledger.check(id)));
            // A return statement writes the annotated body as problem JSON: the union.
            for (const id of [0, 1]) console.log("RESULT " + describe(await ledger.sneak(id)));
        }

        void main();
        """;

    [TypeScriptFact]
    public async Task Each_Answer_Arrives_In_Its_Form()
    {
        await using var backend = await InlineBackend.HostAsync(EmptyErrorArmBackends.Kiosk(EmptyErrorArmBackends.PagesWithProblemDetails));

        var results = await ReplayedResponses.RoundTripAsync(Files.Value, Script, backend.Http);

        Assert.Equal(
            [
                """{"status":401,"kind":"ProblemDetails","title":"Unauthorized"}""",
                """{"status":401,"kind":"DenialProblem","flavor":"sour"}""",
                """{"status":404,"kind":"ProblemDetails","title":"Not Found","unexpected":false}""",
                """{"status":404,"kind":"DenialProblem","flavor":"sour","unexpected":false}""",
                """{"status":404,"kind":"ProblemDetails","title":"Not Found","unexpected":false}""",
                """{"status":404,"kind":"DenialProblem","flavor":"sour","unexpected":false}""",
                """{"status":404,"kind":"ProblemDetails","title":"Not Found","unexpected":false}""",
                """{"status":404,"kind":"DenialProblem","flavor":"sour","unexpected":false}""",
                """{"status":401,"kind":"ProblemDetails","title":"Unauthorized","unexpected":false}""",
                """{"status":401,"kind":"DenialProblem","flavor":"sour","unexpected":false}""",
                """{"status":401,"title":"Unauthorized","unexpected":false}""",
                """{"status":401,"title":"Unauthorized","flavor":"bitter","unexpected":false}""",
                """{"status":401,"title":"Unauthorized","unexpected":false}""",
                """{"status":401,"flavor":"sour","unexpected":false}""",
                """{"status":404,"kind":"ProblemDetails","title":"Not Found","unexpected":false}""",
                """{"status":404,"kind":"DenialProblem","flavor":"sour","unexpected":false}""",
                """{"status":400,"title":"Bad Request","unexpected":false}""",
                """{"status":400,"title":"One or more validation errors occurred.","unexpected":false}""",
                """{"status":401,"title":"Unauthorized","unexpected":false}""",
                """{"status":401,"flavor":"sour","unexpected":false}""",
            ],
            results.Select(r => r.GetRawText()));
    }

    [Fact]
    public void The_Signature_Has_The_ProblemDetails_Next_To_The_Typed_Body()
    {
        var restClient = Files.Value.Single(f => f.RelativePath == "rest-client.ts").Contents;

        static string Split(int status) => $"ApiResponseWithKind<{status}, \"ProblemDetails\", ProblemDetails> | ApiResponseWithKind<{status}, \"DenialProblem\", DenialProblem> | ApiResponseWithoutKind<{status}>";
        Assert.Contains($"    unlockJson(id: number, options?: RequestOptions): Promise<ApiResponse<200, Lantern> | {Split(401)} | UnexpectedResponse>;", restClient, StringComparison.Ordinal);
        Assert.Contains($"    get(id: number, options?: RequestOptions): Promise<ApiResponse<200, Lantern> | {Split(404)} | UnexpectedResponse>;", restClient, StringComparison.Ordinal);
        Assert.Contains($"    findLantern(id: number, options?: RequestOptions): Promise<ApiResponse<200, Lantern> | {Split(404)} | UnexpectedResponse>;", restClient, StringComparison.Ordinal);
        Assert.Contains($"    pass(id: number, options?: RequestOptions): Promise<ApiResponse<200, Lantern> | {Split(401)} | UnexpectedResponse>;", restClient, StringComparison.Ordinal);
        Assert.Contains("    refuse(id: number, options?: RequestOptions): Promise<ApiResponse<200, Lantern> | ApiResponseOptionalBody<401, ProblemDetails | RefusalProblem> | UnexpectedResponse>;", restClient, StringComparison.Ordinal);
        Assert.Contains("    unlock(id: number, options?: RequestOptions): Promise<ApiResponse<200, Lantern> | ApiResponseOptionalBody<401, ProblemDetails | DenialProblem> | UnexpectedResponse>;", restClient, StringComparison.Ordinal);

        var ledger = Interface(restClient, "LedgerClient");
        Assert.Contains($"    get(id: number, options?: RequestOptions): Promise<ApiResponse<200, Lantern> | {Split(404)} | UnexpectedResponse>;", ledger, StringComparison.Ordinal);
        // Under AddProblemDetails() the validation problem has its errors optional (#343): it is both answers.
        Assert.Contains("    check(id: number, options?: RequestOptions): Promise<ApiResponse<200, Lantern> | ApiResponseOptionalBody<400, HttpValidationProblemDetails> | UnexpectedResponse>;", ledger, StringComparison.Ordinal);
        Assert.Contains("    sneak(id: number, options?: RequestOptions): Promise<ApiResponse<200, Lantern> | ApiResponseOptionalBody<401, ProblemDetails | DenialProblem> | UnexpectedResponse>;", ledger, StringComparison.Ordinal);
    }

    /// <summary>The declaration of one client interface, up to its closing brace.</summary>
    private static string Interface(string restClient, string name)
    {
        var start = restClient.IndexOf($"export interface {name} {{", StringComparison.Ordinal);
        Assert.True(start >= 0, name);
        return restClient[start..restClient.IndexOf("\n}", start, StringComparison.Ordinal)];
    }

    [Fact]
    public void Without_Status_Code_Pages_That_Write_ProblemDetails_The_Arm_Is_The_Typed_Body_Optional()
    {
        var files = RecordedRequests.Generate(InlineBackend.Compile(EmptyErrorArmBackends.Kiosk(EmptyErrorArmBackends.Neither)));
        var restClient = files.Single(f => f.RelativePath == "rest-client.ts").Contents;

        Assert.Contains("    unlock(id: number, options?: RequestOptions): Promise<ApiResponse<200, Lantern> | ApiResponseOptionalBody<401, DenialProblem> | UnexpectedResponse>;", restClient, StringComparison.Ordinal);
        Assert.Contains("    get(id: number, options?: RequestOptions): Promise<ApiResponse<200, Lantern> | ApiResponseOptionalBody<404, DenialProblem> | UnexpectedResponse>;", restClient, StringComparison.Ordinal);
        Assert.Contains("    refuse(id: number, options?: RequestOptions): Promise<ApiResponse<200, Lantern> | ApiResponseOptionalBody<401, RefusalProblem> | UnexpectedResponse>;", restClient, StringComparison.Ordinal);
        var ledger = Interface(restClient, "LedgerClient");
        Assert.Contains("    get(id: number, options?: RequestOptions): Promise<ApiResponse<200, Lantern> | ApiResponseOptionalBody<404, DenialProblem> | UnexpectedResponse>;", ledger, StringComparison.Ordinal);
        Assert.Contains("    sneak(id: number, options?: RequestOptions): Promise<ApiResponse<200, Lantern> | ApiResponseOptionalBody<401, DenialProblem> | UnexpectedResponse>;", ledger, StringComparison.Ordinal);
    }
}
