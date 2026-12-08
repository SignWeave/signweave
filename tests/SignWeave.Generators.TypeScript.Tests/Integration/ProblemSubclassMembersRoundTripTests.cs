using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #352: under <c>AddProblemDetails()</c>, registered after <c>AddControllers()</c>, a
/// <c>ProblemDetails</c> subclass that a controller action hands to the problem writer arrives
/// without its own members. The client has them optional in the response shape, the request
/// shape keeps what the server demands; one client reads the answers of both orders of the
/// calls, against a hosted backend.
/// </summary>
public sealed class ProblemSubclassMembersRoundTripTests
{
    private static IReadOnlyList<EmittedFile> Generate(string setup)
        => RecordedRequests.Generate(InlineBackend.Compile(ProblemSubclassBackends.Kiosk(setup)));

    private static readonly Lazy<IReadOnlyList<EmittedFile>> Files = new(() => Generate(ProblemSubclassBackends.After));

    private static string Interface(IReadOnlyList<EmittedFile> files, string name)
    {
        var schema = files.Single(f => f.RelativePath == "schema.ts").Contents;
        var start = schema.IndexOf($"export interface {name} {{", StringComparison.Ordinal);
        Assert.True(start >= 0, $"schema.ts has no interface {name}");
        return schema[start..(schema.IndexOf("\n}", start, StringComparison.Ordinal) + 2)];
    }

    [Fact]
    public void The_Own_Members_Are_Optional_In_The_Response_And_Required_In_The_Request()
    {
        // Absent, never null on the wire: no | null where the member is not nullable.
        var flavor = Interface(Files.Value, "FlavorProblem");
        Assert.Contains("    flavor?: string;\n", flavor, StringComparison.Ordinal);
        Assert.Contains("    heat?: number | null;\n", flavor, StringComparison.Ordinal);
        var spicy = Interface(Files.Value, "SpicyProblem");
        Assert.Contains("    flavor?: string;\n", spicy, StringComparison.Ordinal);
        Assert.Contains("    scoville?: number;\n", spicy, StringComparison.Ordinal);
        // The server demands flavor in a request (required): the request shape has it so.
        Assert.Contains("    flavor: string;\n", Interface(Files.Value, "FlavorProblemInput"), StringComparison.Ordinal);
        Assert.Contains(
            "    get(id: number, options?: RequestOptions): Promise<ApiResponse<200, Lantern> | ApiResponseOptionalBody<409, FlavorProblem> | UnexpectedResponse>;",
            Files.Value.Single(f => f.RelativePath == "rest-client.ts").Contents,
            StringComparison.Ordinal);
    }

    [Fact]
    public void The_Members_Of_Every_Variant_Are_Optional_And_The_Union_Stays()
    {
        var schema = Files.Value.Single(f => f.RelativePath == "schema.ts").Contents;

        Assert.Contains(
            """
            export type PolyProblem =
                ({ $type: "base" } & { type?: string | null; title?: string | null; status?: number | null; detail?: string | null; instance?: string | null; taste?: string; [key: string]: unknown })
                | ({ $type: "hot" } & HotProblem);
            """.ReplaceLineEndings("\n"),
            schema,
            StringComparison.Ordinal);
        Assert.Contains("    glow?: number;\n", Interface(Files.Value, "HotProblem"), StringComparison.Ordinal);
    }

    [Fact]
    public void The_Content_Type_Tells_The_Problem_From_A_Json_Body_Of_The_Status()
    {
        Assert.Contains(
            "    lit(id: number, options?: RequestOptions): Promise<ApiResponse<200, Lantern> | ApiResponseWithKind<409, \"FlavorProblem\", FlavorProblem> | ApiResponseWithKind<409, \"Lamp\", Lamp> | ApiResponseWithoutKind<409> | UnexpectedResponse>;",
            Files.Value.Single(f => f.RelativePath == "rest-client.ts").Contents,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Without_AddProblemDetails_The_Members_Stay_Required()
    {
        var files = Generate(ProblemSubclassBackends.Without);

        var flavor = Interface(files, "FlavorProblem");
        Assert.Contains("    flavor: string;\n", flavor, StringComparison.Ordinal);
        Assert.Contains("    heat: number | null;\n", flavor, StringComparison.Ordinal);
        Assert.Contains("    scoville: number;\n", Interface(files, "SpicyProblem"), StringComparison.Ordinal);
        // The request shape is a type of its own already (heat may be left out of a request), and the same.
        Assert.Equal(Interface(files, "FlavorProblemInput"), Interface(Files.Value, "FlavorProblemInput"));
    }

    private const string Script = """
        import { createKioskClient } from "./rest-client";
        import { adapter } from "./recorder";

        const kiosk = createKioskClient(adapter);

        async function main(): Promise<void> {
            for (const r of [await kiosk.get(0), await kiosk.spicy(0), await kiosk.clash(0)]) {
                if (!r.unexpected && r.status === 409) {
                    // Optional: the caller checks it.
                    const flavor = r.body?.flavor;
                    console.log("RESULT " + JSON.stringify({ title: r.body?.title, flavor: flavor === undefined ? "undefined" : flavor, kioskId: r.body?.["kioskId"] }));
                } else console.log("RESULT " + JSON.stringify({ status: r.status }));
            }

            const tasted = await kiosk.taste({ title: "Taste", flavor: "sweet" });
            console.log("RESULT " + JSON.stringify({ status: tasted.status, flavor: !tasted.unexpected && tasted.status === 200 ? tasted.body.flavor : "none" }));

            // The problem by its content type, the lamp as JSON.
            for (const r of [await kiosk.lit(0), await kiosk.lit(1)]) {
                if (!r.unexpected && r.status === 409 && r.kind !== undefined)
                    console.log("RESULT " + JSON.stringify(r.kind === "FlavorProblem" ? { kind: r.kind, title: r.body.title } : { kind: r.kind, shade: r.body.shade }));
                else console.log("RESULT " + JSON.stringify({ status: r.status }));
            }

            // Without its discriminator no branch of the union matches.
            const poly = await kiosk.poly();
            if (!poly.unexpected && poly.status === 409 && poly.body !== undefined) {
                const body = poly.body;
                console.log("RESULT " + JSON.stringify({ title: body.title, type: body.$type === "hot" ? "hot" : body.$type === "base" ? "base" : "undefined", taste: body.taste === undefined ? "undefined" : body.taste }));
            } else console.log("RESULT " + JSON.stringify({ status: poly.status }));
        }

        void main();
        """;

    [TypeScriptTheory]
    [InlineData(ProblemSubclassBackends.After, false)]
    [InlineData(ProblemSubclassBackends.Before, true)]
    public async Task Through_The_Problem_Writer_The_Members_Arrive_Only_Where_Mvcs_Writer_Does_Not_Write_It(string setup, bool withMembers)
    {
        await using var backend = await InlineBackend.HostAsync(ProblemSubclassBackends.Kiosk(setup));

        var results = await ReplayedResponses.RoundTripAsync(Files.Value, Script, backend.Http);

        Assert.Equal(
            [
                withMembers ? """{"title":"Flavor clash","flavor":"sour","kioskId":"k-7"}""" : """{"title":"Flavor clash","flavor":"undefined","kioskId":"k-7"}""",
                withMembers ? """{"title":"Conflict","flavor":"hot"}""" : """{"title":"Conflict","flavor":"undefined"}""",
                """{"title":"Flavor clash","flavor":"sour","kioskId":"k-7"}""",
                """{"status":200,"flavor":"sweet"}""",
                """{"kind":"FlavorProblem","title":"Flavor clash"}""",
                """{"kind":"Lamp","shade":"red"}""",
                // The service's writer, first where AddProblemDetails() comes first, writes the
                // variant's members, but no discriminator either.
                withMembers ? """{"title":"Too hot","type":"undefined","taste":"smoky"}""" : """{"title":"Too hot","type":"undefined","taste":"undefined"}""",
            ],
            results.Select(r => r.GetRawText()));
    }

    [TypeScriptFact]
    public async Task Without_AddProblemDetails_The_Lamp_And_The_Discriminator_Arrive_As_Well()
    {
        await using var backend = await InlineBackend.HostAsync(ProblemSubclassBackends.Kiosk(ProblemSubclassBackends.Without));

        var results = await ReplayedResponses.RoundTripAsync(Files.Value, Script, backend.Http);

        Assert.Equal(
            [
                """{"kind":"FlavorProblem","title":"Flavor clash"}""",
                """{"kind":"Lamp","shade":"red"}""",
                """{"title":"Too hot","type":"hot","taste":"smoky"}""",
            ],
            results.Skip(4).Select(r => r.GetRawText()));
    }

    /// <summary>Code of a caller's own, under the repository's strict options (exactOptionalPropertyTypes among them).</summary>
    private const string Caller = """
        import type { FlavorProblem, FlavorProblemInput, SpicyProblem } from "./schema";

        export function toBase(problem: SpicyProblem): FlavorProblem { return problem; }
        export function flavor(problem: FlavorProblem): string { return problem.flavor ?? "unknown"; }
        export function narrowed(problem: FlavorProblem): number { return problem.flavor !== undefined ? problem.flavor.length : 0; }
        export function input(flavor: string): FlavorProblemInput { return { flavor }; }
        """;

    [TypeScriptFact]
    public void Code_That_Checks_The_Members_Type_Checks()
    {
        TypeScriptCheck.AssertTypeChecks(Files.Value.Select(f => (f.RelativePath, f.Contents)).Append(("caller.ts", Caller)));
    }

    /// <summary>Code of a caller's own that sends a value of the response shape: the breaking change the changelog names.</summary>
    private const string Resender = """
        import type { KioskClient } from "./rest-client";
        import type { FlavorProblem } from "./schema";

        export function resend(client: KioskClient, problem: FlavorProblem) { return client.taste(problem); }
        """;

    [TypeScriptFact]
    public void A_Value_Of_The_Response_Shape_Is_No_Request_Body()
    {
        // flavor may be absent in FlavorProblem, the request shape FlavorProblemInput demands it.
        var error = Assert.ThrowsAny<Exception>(() => TypeScriptCheck.AssertTypeChecks(Files.Value.Select(f => (f.RelativePath, f.Contents)).Append(("resender.ts", Resender))));
        Assert.Contains("TS2379", error.Message, StringComparison.Ordinal);
    }
}
