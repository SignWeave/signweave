using SignWeave.Config;
using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #358: a 400 arm with the framework's plain <c>ProblemDetails</c> and a validation problem.
/// Without <c>responses.problemDiscriminator</c> the body is their union, which a caller reads
/// without being told which one arrived; with it, and a backend that writes the member, the arm
/// is split by <c>kind</c>; against a hosted backend.
/// </summary>
public sealed class ProblemPairRoundTripTests
{
    private static readonly Lazy<IReadOnlyList<EmittedFile>> Untold = new(() => RecordedRequests.Generate(
        InlineBackend.Compile(ProblemPairBackends.Kiosk(ProblemPairBackends.Without, discriminator: false)), validationArm: true));

    private static readonly Lazy<IReadOnlyList<EmittedFile>> Told = new(() => RecordedRequests.Generate(
        InlineBackend.Compile(ProblemPairBackends.Kiosk(ProblemPairBackends.Without, discriminator: true)), ConfigLoader.Parse(ProblemPairBackends.DiscriminatorConfig), validationArm: true));

    private static string RestClient(IReadOnlyList<EmittedFile> files) => files.Single(f => f.RelativePath == "rest-client.ts").Contents;

    [Fact]
    public void Without_A_Discriminator_The_Body_Is_The_Union()
    {
        Assert.Contains("    rename(id: number, body: SignalDraft, options?: RequestOptions): Promise<ApiResponse<200, Signal> | ApiResponseOptionalBody<400, ProblemDetails | ValidationProblemDetails> | UnexpectedResponse>;", RestClient(Untold.Value), StringComparison.Ordinal);
        Assert.Contains("    check(body: SignalDraft, options?: RequestOptions): Promise<ApiResponse<201, Signal> | ApiResponseOptionalBody<400, HttpValidationProblemDetails | ProblemDetails> | UnexpectedResponse>;", RestClient(Untold.Value), StringComparison.Ordinal);
    }

    [Fact]
    public void With_A_Discriminator_The_Arm_Is_Split_By_Kind()
    {
        Assert.Contains("    rename(id: number, body: SignalDraft, options?: RequestOptions): Promise<ApiResponse<200, Signal> | ApiResponseWithKind<400, \"ValidationProblemDetails\", ValidationProblemDetails> | ApiResponseWithKind<400, \"ProblemDetails\", ProblemDetails> | ApiResponseWithoutKind<400> | UnexpectedResponse>;", RestClient(Told.Value), StringComparison.Ordinal);
        Assert.Contains("    check(body: SignalDraft, options?: RequestOptions): Promise<ApiResponse<201, Signal> | ApiResponseWithKind<400, \"HttpValidationProblemDetails\", HttpValidationProblemDetails> | ApiResponseWithKind<400, \"ProblemDetails\", ProblemDetails> | ApiResponseWithoutKind<400> | UnexpectedResponse>;", RestClient(Told.Value), StringComparison.Ordinal);
    }

    private const string UntoldScript = """
        import { createSignalsClient } from "./rest-client";
        import { adapter } from "./recorder";

        const signals = createSignalsClient(adapter);

        async function main(): Promise<void> {
            for (const [id, name] of [[1, null], [0, "Beacon"]] as const) {
                const r = await signals.rename(id, { name: name as unknown as string });
                if (!r.unexpected && r.status === 400 && r.body !== undefined) {
                    // Not told apart: errors is there where a validation problem arrived.
                    const errors = r.body["errors"] as { [key: string]: string[] } | undefined;
                    console.log("RESULT " + JSON.stringify({ status: r.status, title: r.body.title, fields: errors === undefined ? "none" : Object.keys(errors) }));
                } else console.log("RESULT " + JSON.stringify({ status: r.status }));
            }
        }

        void main();
        """;

    private const string ToldScript = """
        import { createSignalsClient } from "./rest-client";
        import { adapter } from "./recorder";

        const signals = createSignalsClient(adapter);

        async function main(): Promise<void> {
            for (const [id, name] of [[1, null], [0, "Beacon"]] as const) {
                const r = await signals.rename(id, { name: name as unknown as string });
                if (!r.unexpected && r.status === 400 && r.kind === "ValidationProblemDetails") console.log("RESULT " + JSON.stringify({ kind: r.kind, fields: Object.keys(r.body.errors) }));
                else if (!r.unexpected && r.status === 400 && r.kind === "ProblemDetails") console.log("RESULT " + JSON.stringify({ kind: r.kind, title: r.body.title }));
                else console.log("RESULT " + JSON.stringify({ status: r.status, unexpected: r.unexpected === true }));
            }
            for (const name of ["taken", null]) {
                const r = await signals.check({ name: name as unknown as string });
                if (!r.unexpected && r.status === 400 && r.kind === "HttpValidationProblemDetails") console.log("RESULT " + JSON.stringify({ kind: r.kind, fields: Object.keys(r.body.errors) }));
                else console.log("RESULT " + JSON.stringify({ status: r.status, unexpected: r.unexpected === true }));
            }
        }

        void main();
        """;

    [TypeScriptTheory]
    [InlineData(ProblemPairBackends.Without)]
    [InlineData(ProblemPairBackends.BeforeWithPages)]
    public async Task Without_A_Discriminator_Both_Answers_Arrive_In_The_Union(string setup)
    {
        await using var backend = await InlineBackend.HostAsync(ProblemPairBackends.Kiosk(setup, discriminator: false));

        var results = await ReplayedResponses.RoundTripAsync(Untold.Value, UntoldScript, backend.Http);

        Assert.Equal(
            [
                """{"status":400,"title":"One or more validation errors occurred.","fields":["Name"]}""",
                """{"status":400,"title":"Signal 0 is reserved","fields":"none"}""",
            ],
            results.Select(r => r.GetRawText()));
    }

    [TypeScriptTheory]
    [InlineData(ProblemPairBackends.Without)]
    [InlineData(ProblemPairBackends.BeforeWithPages)]
    public async Task With_A_Discriminator_Each_Answer_Arrives_As_Its_Kind(string setup)
    {
        await using var backend = await InlineBackend.HostAsync(ProblemPairBackends.Kiosk(setup, discriminator: true));

        var results = await ReplayedResponses.RoundTripAsync(Told.Value, ToldScript, backend.Http);

        Assert.Equal(
            [
                // Model validation's 400 and the middleware's plain problem.
                """{"kind":"ValidationProblemDetails","fields":["Name"]}""",
                """{"kind":"ProblemDetails","title":"Signal 0 is reserved"}""",
                // The action's validation problem through the problem writer, and model validation's.
                """{"kind":"HttpValidationProblemDetails","fields":["name"]}""",
                """{"kind":"HttpValidationProblemDetails","fields":["Name"]}""",
            ],
            results.Select(r => r.GetRawText()));
    }

    [TypeScriptFact]
    public async Task An_Answer_Without_The_Member_Is_None_Of_The_Forms_And_Arrives_In_The_Catch_All_Arm()
    {
        // The key is declared, the backend does not write the member: neither form's test passes.
        await using var backend = await InlineBackend.HostAsync(ProblemPairBackends.Kiosk(ProblemPairBackends.Without, discriminator: false));

        var results = await ReplayedResponses.RoundTripAsync(Told.Value, ToldScript, backend.Http);

        Assert.Equal("""{"status":400,"unexpected":true}""", results[0].GetRawText());
        Assert.Equal("""{"status":400,"unexpected":true}""", results[1].GetRawText());
    }

    [TypeScriptFact]
    public void Both_Clients_Type_Check()
    {
        TypeScriptCheck.AssertTypeChecks(Untold.Value.Select(f => (f.RelativePath, f.Contents)).Append(("main.ts", UntoldScript)).Append(("recorder.ts", RecordedRequests.Recorder)));
        TypeScriptCheck.AssertTypeChecks(Told.Value.Select(f => (f.RelativePath, f.Contents)).Append(("main.ts", ToldScript)).Append(("recorder.ts", RecordedRequests.Recorder)));
    }
}
