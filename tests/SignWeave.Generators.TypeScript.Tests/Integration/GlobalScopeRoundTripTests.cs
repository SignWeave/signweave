using SignWeave.Config;
using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #358: a middleware's 400 <c>ProblemDetails</c> declared with <c>scope: answered</c>. The
/// operation with model validation's 400 gets the pair, as with an entry without the key; a
/// <c>GET</c> and a <c>DELETE</c> without input keep what they are without the entry, and the
/// middleware's answer to them arrives in the catch-all arm; against a hosted backend.
/// </summary>
public sealed class GlobalScopeRoundTripTests
{
    private static readonly Lazy<IReadOnlyList<EmittedFile>> Untold = new(() => Generate(GlobalScopeBackends.Config, discriminator: false));

    private static readonly Lazy<IReadOnlyList<EmittedFile>> Told = new(() => Generate(GlobalScopeBackends.ConfigWithDiscriminator, discriminator: true));

    private static IReadOnlyList<EmittedFile> Generate(string? yaml, bool discriminator)
        => RecordedRequests.Generate(
            InlineBackend.Compile(GlobalScopeBackends.Kiosk(ProblemPairBackends.Without, discriminator)), yaml is null ? null : ConfigLoader.Parse(yaml), validationArm: true);

    private static string RestClient(IReadOnlyList<EmittedFile> files) => files.Single(f => f.RelativePath == "rest-client.ts").Contents;

    private static string Method(IReadOnlyList<EmittedFile> files, string name)
        => RestClient(files).Split('\n').Single(line => line.StartsWith($"    {name}(", StringComparison.Ordinal));

    [Fact]
    public void Only_The_Operation_That_Answers_400_Gets_The_Arm()
    {
        Assert.Equal(
            "    rename(id: number, body: BeaconDraft, options?: RequestOptions): Promise<ApiResponse<200, Beacon> | ApiResponseOptionalBody<400, ProblemDetails | ValidationProblemDetails> | UnexpectedResponse>;",
            Method(Untold.Value, "rename"));
        Assert.Equal("    get(id: number, options?: RequestOptions): Promise<ApiResponse<200, Beacon> | UnexpectedResponse>;", Method(Untold.Value, "get"));
        Assert.Equal("    remove(id: number, options?: RequestOptions): Promise<ApiResponseNoBody<204> | UnexpectedResponse>;", Method(Untold.Value, "remove"));
    }

    [Fact]
    public void Where_It_Applies_It_Is_The_Entry_Without_The_Key_And_Elsewhere_No_Entry()
    {
        var unscoped = Generate(GlobalScopeBackends.Unscoped, discriminator: false);
        var without = Generate(null, discriminator: false);

        Assert.Equal(Method(unscoped, "rename"), Method(Untold.Value, "rename"));
        // The BadRequest() in the action's code counts: the arm is the unscoped one.
        Assert.Equal(Method(unscoped, "legacy"), Method(Untold.Value, "legacy"));
        Assert.Equal(
            "    legacy(id: number, options?: RequestOptions): Promise<ApiResponse<200, Beacon> | ApiResponseOptionalBody<400, ProblemDetails> | UnexpectedResponse>;",
            Method(Untold.Value, "legacy"));
        Assert.Equal(Method(without, "get"), Method(Untold.Value, "get"));
        Assert.Equal(Method(without, "remove"), Method(Untold.Value, "remove"));
        Assert.NotEqual(Method(unscoped, "get"), Method(Untold.Value, "get"));
        // The types are those of the entry without the key: the rename has both problems.
        Assert.Equal(
            unscoped.Single(f => f.RelativePath == "schema.ts").Contents,
            Untold.Value.Single(f => f.RelativePath == "schema.ts").Contents);
    }

    [Fact]
    public void With_A_Discriminator_The_Arm_Is_Split_By_Kind()
    {
        Assert.Equal(
            "    rename(id: number, body: BeaconDraft, options?: RequestOptions): Promise<ApiResponse<200, Beacon> | ApiResponseWithKind<400, \"ValidationProblemDetails\", ValidationProblemDetails> | ApiResponseWithKind<400, \"ProblemDetails\", ProblemDetails> | ApiResponseWithoutKind<400> | UnexpectedResponse>;",
            Method(Told.Value, "rename"));
        Assert.Equal("    get(id: number, options?: RequestOptions): Promise<ApiResponse<200, Beacon> | UnexpectedResponse>;", Method(Told.Value, "get"));
    }

    private const string UntoldScript = """
        import { createBeaconsClient } from "./rest-client";
        import { adapter } from "./recorder";

        const beacons = createBeaconsClient(adapter);

        async function main(): Promise<void> {
            for (const [id, name] of [[1, null], [0, "Signal"]] as const) {
                const r = await beacons.rename(id, { name: name as unknown as string });
                if (!r.unexpected && r.status === 400 && r.body !== undefined) {
                    const errors = r.body["errors"] as { [key: string]: string[] } | undefined;
                    console.log("RESULT " + JSON.stringify({ status: r.status, title: r.body.title, fields: errors === undefined ? "none" : Object.keys(errors) }));
                } else console.log("RESULT " + JSON.stringify({ status: r.status }));
            }
            await others();
            // The BadRequest() of the action's code: the typed 400 arm.
            const legacy = await beacons.legacy(0);
            if (!legacy.unexpected && legacy.status === 400) console.log("RESULT " + JSON.stringify({ status: legacy.status, title: legacy.body?.title }));
            else console.log("RESULT " + JSON.stringify({ status: legacy.status, unexpected: legacy.unexpected === true }));
        }

        // The middleware's 400 to an operation without the arm: the catch-all arm, with its JSON.
        async function others(): Promise<void> {
            for (const id of [1, 0]) {
                const got = await beacons.get(id);
                if (got.unexpected) console.log("RESULT " + JSON.stringify({ status: got.status, unexpected: true, title: (got.json as { title?: string } | undefined)?.title }));
                else console.log("RESULT " + JSON.stringify({ status: got.status, name: got.body.name }));
                const removed = await beacons.remove(id);
                if (removed.unexpected) console.log("RESULT " + JSON.stringify({ status: removed.status, unexpected: true, title: (removed.json as { title?: string } | undefined)?.title }));
                else console.log("RESULT " + JSON.stringify({ status: removed.status }));
            }
        }

        void main();
        """;

    private const string ToldScript = """
        import { createBeaconsClient } from "./rest-client";
        import { adapter } from "./recorder";

        const beacons = createBeaconsClient(adapter);

        async function main(): Promise<void> {
            for (const [id, name] of [[1, null], [0, "Signal"]] as const) {
                const r = await beacons.rename(id, { name: name as unknown as string });
                if (!r.unexpected && r.status === 400 && r.kind === "ValidationProblemDetails") console.log("RESULT " + JSON.stringify({ kind: r.kind, fields: Object.keys(r.body.errors) }));
                else if (!r.unexpected && r.status === 400 && r.kind === "ProblemDetails") console.log("RESULT " + JSON.stringify({ kind: r.kind, title: r.body.title }));
                else console.log("RESULT " + JSON.stringify({ status: r.status, unexpected: r.unexpected === true }));
            }
            const got = await beacons.get(0);
            console.log("RESULT " + JSON.stringify({ status: got.status, unexpected: got.unexpected === true }));
        }

        void main();
        """;

    [TypeScriptTheory]
    [InlineData(ProblemPairBackends.Without)]
    [InlineData(ProblemPairBackends.BeforeWithPages)]
    public async Task Without_A_Discriminator_The_Arm_Has_Both_And_The_Others_Take_The_Answer_As_Unexpected(string setup)
    {
        await using var backend = await InlineBackend.HostAsync(GlobalScopeBackends.Kiosk(setup, discriminator: false));

        var results = await ReplayedResponses.RoundTripAsync(Untold.Value, UntoldScript, backend.Http);

        Assert.Equal(
            [
                """{"status":400,"title":"One or more validation errors occurred.","fields":["Name"]}""",
                """{"status":400,"title":"Beacon 0 is sealed","fields":"none"}""",
                """{"status":200,"name":"Lantern"}""",
                """{"status":204}""",
                """{"status":400,"unexpected":true,"title":"Beacon 0 is sealed"}""",
                """{"status":400,"unexpected":true,"title":"Beacon 0 is sealed"}""",
                """{"status":400,"title":"Bad Request"}""",
            ],
            results.Select(r => r.GetRawText()));
    }

    [TypeScriptTheory]
    [InlineData(ProblemPairBackends.Without)]
    [InlineData(ProblemPairBackends.BeforeWithPages)]
    public async Task With_A_Discriminator_Each_Problem_Arrives_As_Its_Kind_Where_The_Arm_Is(string setup)
    {
        await using var backend = await InlineBackend.HostAsync(GlobalScopeBackends.Kiosk(setup, discriminator: true));

        var results = await ReplayedResponses.RoundTripAsync(Told.Value, ToldScript, backend.Http);

        Assert.Equal(
            [
                """{"kind":"ValidationProblemDetails","fields":["Name"]}""",
                """{"kind":"ProblemDetails","title":"Beacon 0 is sealed"}""",
                """{"status":400,"unexpected":true}""",
            ],
            results.Select(r => r.GetRawText()));
    }

    [TypeScriptFact]
    public void Both_Clients_Type_Check()
    {
        TypeScriptCheck.AssertTypeChecks(Untold.Value.Select(f => (f.RelativePath, f.Contents)).Append(("main.ts", UntoldScript)).Append(("recorder.ts", RecordedRequests.Recorder)));
        TypeScriptCheck.AssertTypeChecks(Told.Value.Select(f => (f.RelativePath, f.Contents)).Append(("main.ts", ToldScript)).Append(("recorder.ts", RecordedRequests.Recorder)));
    }
}
