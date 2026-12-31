using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #344: the middleware's empty 401 or 403 under <c>[Authorize]</c> next to a body something else
/// types. Status code pages with <c>AddProblemDetails()</c>, registered before authorization,
/// fill the middleware's answer with a <c>ProblemDetails</c>, so the arm has it next to the typed
/// body; against a hosted backend.
/// </summary>
public sealed class AuthorizeEmptyArmRoundTripTests
{
    private static readonly Lazy<IReadOnlyList<EmittedFile>> Files = new(() =>
        RecordedRequests.Generate(InlineBackend.Compile(AuthorizeEmptyArmBackends.Kiosk(AuthorizeEmptyArmBackends.PagesBefore))));

    private const string Script = """
        import { createVaultClient } from "./rest-client";
        import { adapter } from "./recorder";

        const vault = createVaultClient(adapter);

        type Answer = { status: number; kind?: string | undefined; body?: unknown; unexpected?: boolean | undefined };

        // What arrived: the kind, and the title of a problem or the flavor of a denial.
        function describe(r: Answer): string {
            const body = r.body as { title?: string; flavor?: string } | undefined;
            return JSON.stringify({ status: r.status, kind: r.kind, title: body?.title, flavor: body?.flavor, unexpected: r.unexpected === true });
        }

        async function main(): Promise<void> {
            // The middleware's 401 without a caller, the action's own with one.
            for (const caller of [null, "ann"]) {
                const r = await vault.get(caller === null ? 0 : 1, { caller });
                // Narrowed by the kind, each body has its own type.
                if (!r.unexpected && r.status === 401 && r.kind === "DenialProblem") {
                    const flavor: string = r.body.flavor;
                    console.log("RESULT " + JSON.stringify({ status: r.status, kind: r.kind, flavor }));
                } else if (!r.unexpected && r.status === 401 && r.kind === "ProblemDetails") {
                    const title: string | null | undefined = r.body.title;
                    console.log("RESULT " + JSON.stringify({ status: r.status, kind: r.kind, title }));
                } else console.log("RESULT " + describe(r));
            }
            // The middleware's 403 for a caller without the role, the action's own with it.
            console.log("RESULT " + describe(await vault.guard(0, { caller: "ann", roles: null })));
            console.log("RESULT " + describe(await vault.guard(1, { caller: "ann", roles: "keeper" })));
            console.log("RESULT " + describe(await vault.pass(0, { caller: null })));
            console.log("RESULT " + describe(await vault.pass(1, { caller: "ann" })));
            // Not told apart: the union.
            console.log("RESULT " + describe(await vault.refuse(0, { caller: null })));
            console.log("RESULT " + describe(await vault.refuse(1, { caller: "ann" })));
            // Nothing types the 401: as before.
            console.log("RESULT " + describe(await vault.plain(0, { caller: null })));
        }

        void main();
        """;

    [TypeScriptFact]
    public async Task Each_Answer_Arrives_In_Its_Form()
    {
        await using var backend = await InlineBackend.HostAsync(AuthorizeEmptyArmBackends.Kiosk(AuthorizeEmptyArmBackends.PagesBefore));

        var results = await ReplayedResponses.RoundTripAsync(Files.Value, Script, backend.Http);

        Assert.Equal(
            [
                """{"status":401,"kind":"ProblemDetails","title":"Unauthorized"}""",
                """{"status":401,"kind":"DenialProblem","flavor":"sour"}""",
                """{"status":403,"kind":"ProblemDetails","title":"Forbidden","unexpected":false}""",
                """{"status":403,"kind":"DenialProblem","flavor":"sour","unexpected":false}""",
                """{"status":401,"kind":"ProblemDetails","title":"Unauthorized","unexpected":false}""",
                """{"status":401,"kind":"DenialProblem","flavor":"sour","unexpected":false}""",
                """{"status":401,"title":"Unauthorized","unexpected":false}""",
                """{"status":401,"title":"Unauthorized","flavor":"bitter","unexpected":false}""",
                """{"status":401,"title":"Unauthorized","unexpected":false}""",
            ],
            results.Select(r => r.GetRawText()));
    }

    [TypeScriptFact]
    public async Task Where_The_Pages_Run_After_Authorization_The_Middleware_s_Answer_Arrives_Without_A_Kind()
    {
        // The order is not read: the same client, whose ProblemDetails form never arrives here.
        var after = RecordedRequests.Generate(InlineBackend.Compile(AuthorizeEmptyArmBackends.Kiosk(AuthorizeEmptyArmBackends.PagesAfter)));
        Assert.Equal(Files.Value.Select(f => f.Contents), after.Select(f => f.Contents));
        await using var backend = await InlineBackend.HostAsync(AuthorizeEmptyArmBackends.Kiosk(AuthorizeEmptyArmBackends.PagesAfter));

        var results = await ReplayedResponses.RoundTripAsync(Files.Value, Script, backend.Http);

        Assert.Equal(
            [
                """{"status":401,"unexpected":false}""",
                """{"status":401,"kind":"DenialProblem","flavor":"sour"}""",
                """{"status":403,"unexpected":false}""",
                """{"status":403,"kind":"DenialProblem","flavor":"sour","unexpected":false}""",
                """{"status":401,"unexpected":false}""",
                """{"status":401,"kind":"DenialProblem","flavor":"sour","unexpected":false}""",
                """{"status":401,"unexpected":false}""",
                """{"status":401,"title":"Unauthorized","flavor":"bitter","unexpected":false}""",
                """{"status":401,"unexpected":false}""",
            ],
            results.Select(r => r.GetRawText()));
    }

    /// <summary>
    /// The shipped adapter calls <c>onUnauthorized</c> for the 401 of an operation that is not
    /// anonymous, also where its arm is split by kind; <c>false</c> hands the arm over.
    /// </summary>
    [TypeScriptFact(Timeout = 60_000)]
    public async Task OnUnauthorized_Is_Called_For_A_401_Arm_With_Kinds()
    {
        const string script = """
            import { createVaultClient } from "./rest-client";
            import { createHttpAdapter } from "./runtime/http-client";

            async function main(): Promise<void> {
                const calls: unknown[] = [];
                const adapter = createHttpAdapter({
                    baseUrl: url,
                    onUnauthorized: async ({ response, operation }) => {
                        calls.push({ operation, contentType: response.headers.get("content-type") });
                        return false;
                    },
                });
                const vault = createVaultClient(adapter);
                const r = await vault.get(0, { caller: null });
                console.log(JSON.stringify({ status: r.status, kind: r.unexpected ? "unexpected" : r.status === 401 ? r.kind : "success", calls }));
            }

            main().catch((e: unknown) => console.log("failed: " + (e instanceof Error ? e.message : String(e))));
            """;
        var source = AuthorizeEmptyArmBackends.Kiosk(AuthorizeEmptyArmBackends.PagesBefore);
        await using var backend = await InlineBackend.HostAsync(source, listen: true);
        var main = $"const url = \"{backend.BaseUrl}\";\n" + script;
        // The backend answers on thread-pool threads while Node runs.
        var output = await Task.Run(() => TypeScriptCheck.Run([.. Files.Value.Select(f => (f.RelativePath, f.Contents)), ("main.ts", main)], "main.ts"));

        Assert.Equal(
            """{"status":401,"kind":"ProblemDetails","calls":[{"operation":{"controller":"vault","action":"get","anonymous":false},"contentType":"application/problem+json; charset=utf-8"}]}""",
            output.Trim());
    }

    [Fact]
    public void The_Signature_Has_The_ProblemDetails_Next_To_The_Typed_Body()
    {
        var restClient = Files.Value.Single(f => f.RelativePath == "rest-client.ts").Contents;

        static string Split(int status) => $"ApiResponseWithKind<{status}, \"ProblemDetails\", ProblemDetails> | ApiResponseWithKind<{status}, \"DenialProblem\", DenialProblem> | ApiResponseWithoutKind<{status}>";
        Assert.Contains($"    get(id: number, params: VaultGetParams, options?: RequestOptions): Promise<ApiResponse<200, Lantern> | {Split(401)} | UnexpectedResponse>;", restClient, StringComparison.Ordinal);
        Assert.Contains($"    guard(id: number, params: VaultGuardParams, options?: RequestOptions): Promise<ApiResponse<200, Lantern> | ApiResponseOptionalBody<401, ProblemDetails> | {Split(403)} | UnexpectedResponse>;", restClient, StringComparison.Ordinal);
        Assert.Contains($"    pass(id: number, params: VaultPassParams, options?: RequestOptions): Promise<ApiResponse<200, Lantern> | {Split(401)} | UnexpectedResponse>;", restClient, StringComparison.Ordinal);
        Assert.Contains("    refuse(id: number, params: VaultRefuseParams, options?: RequestOptions): Promise<ApiResponse<200, Lantern> | ApiResponseOptionalBody<401, ProblemDetails | RefusalProblem> | UnexpectedResponse>;", restClient, StringComparison.Ordinal);
        Assert.Contains("    plain(id: number, params: VaultPlainParams, options?: RequestOptions): Promise<ApiResponse<200, Lantern> | ApiResponseOptionalBody<401, ProblemDetails> | UnexpectedResponse>;", restClient, StringComparison.Ordinal);
    }

    [Fact]
    public void Without_Status_Code_Pages_That_Write_ProblemDetails_The_Arm_Is_The_Typed_Body_Optional()
    {
        var files = RecordedRequests.Generate(InlineBackend.Compile(AuthorizeEmptyArmBackends.Kiosk(AuthorizeEmptyArmBackends.Neither)));
        var restClient = files.Single(f => f.RelativePath == "rest-client.ts").Contents;

        Assert.Contains("    get(id: number, params: VaultGetParams, options?: RequestOptions): Promise<ApiResponse<200, Lantern> | ApiResponseOptionalBody<401, DenialProblem> | UnexpectedResponse>;", restClient, StringComparison.Ordinal);
        Assert.Contains("    guard(id: number, params: VaultGuardParams, options?: RequestOptions): Promise<ApiResponse<200, Lantern> | ApiResponseNoBody<401> | ApiResponseOptionalBody<403, DenialProblem> | UnexpectedResponse>;", restClient, StringComparison.Ordinal);
        Assert.Contains("    refuse(id: number, params: VaultRefuseParams, options?: RequestOptions): Promise<ApiResponse<200, Lantern> | ApiResponseOptionalBody<401, RefusalProblem> | UnexpectedResponse>;", restClient, StringComparison.Ordinal);
    }
}
