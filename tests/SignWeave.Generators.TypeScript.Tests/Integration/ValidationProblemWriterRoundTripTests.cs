using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #367: under <c>AddProblemDetails()</c>, registered after <c>AddControllers()</c>, a validation
/// problem that a controller action declares for 400 and answers through the problem writer
/// arrives without its <c>errors</c>, next to model validation's 400, which has them. The client
/// has <c>errors</c> optional, the arm stays; one client, in Node with the shipped adapter, reads
/// both answers from a backend on a local port.
/// </summary>
public sealed class ValidationProblemWriterRoundTripTests
{
    private static IReadOnlyList<EmittedFile> Generate(string setup)
        => RecordedRequests.Generate(InlineBackend.Compile(ValidationProblemWriterBackends.Harbor(setup)), validationArm: true);

    private static readonly Lazy<IReadOnlyList<EmittedFile>> Files = new(() => Generate(ValidationProblemWriterBackends.After));

    private static string Schema(IReadOnlyList<EmittedFile> files) => files.Single(f => f.RelativePath == "schema.ts").Contents;

    [Fact]
    public void The_Errors_Are_Optional_And_The_Arm_Stays()
    {
        Assert.Contains("    errors?: { [key: string]: string[] };\n", Schema(Files.Value), StringComparison.Ordinal);
        Assert.Contains(
            "upload(form: { file: Blob }, options?: RequestOptions): Promise<ApiResponse<201, Crate> | ApiResponseOptionalBody<400, HttpValidationProblemDetails> | UnexpectedResponse>;",
            Files.Value.Single(f => f.RelativePath == "rest-client.ts").Contents,
            StringComparison.Ordinal);
        Assert.Contains("    errors: { [key: string]: string[] };\n", Schema(Generate(ValidationProblemWriterBackends.Without)), StringComparison.Ordinal);
    }

    private const string Script = """
        import { createCratesClient } from "./rest-client";
        import { createHttpAdapter } from "./runtime/http-client";

        async function main(): Promise<void> {
            const crates = createCratesClient(createHttpAdapter({ baseUrl: url }));
            // The action's own 400, a form without its file (model validation's), a crate.
            for (const form of [{ file: new File([], "empty.txt") }, { file: undefined as unknown as Blob }, { file: new File(["x"], "crate.txt") }]) {
                const r = await crates.upload(form);
                if (!r.unexpected && r.status === 400) {
                    // Optional: the caller checks it.
                    const errors = r.body?.errors;
                    console.log("RESULT " + JSON.stringify({ status: r.status, errors: errors === undefined ? "undefined" : Object.keys(errors) }));
                } else console.log("RESULT " + JSON.stringify({ status: r.status }));
            }
        }

        main().catch((e: unknown) => console.log("failed: " + (e instanceof Error ? e.message : String(e))));
        """;

    [TypeScriptTheory(Timeout = 60_000)]
    [InlineData(ValidationProblemWriterBackends.After, false)]
    [InlineData(ValidationProblemWriterBackends.Without, true)]
    public async Task The_Actions_Own_400_Has_Its_Errors_Only_Where_Mvcs_Writer_Does_Not_Write_It(string setup, bool withErrors)
    {
        await using var backend = await InlineBackend.HostAsync(ValidationProblemWriterBackends.Harbor(setup), listen: true);
        var script = $"const url = \"{backend.BaseUrl}\";\n" + Script;
        // The backend answers on thread-pool threads while Node runs.
        var output = await Task.Run(() => TypeScriptCheck.Run([.. Files.Value.Select(f => (f.RelativePath, f.Contents)), ("main.ts", script)], "main.ts"));

        Assert.Equal(
            [
                withErrors ? """RESULT {"status":400,"errors":["file"]}""" : """RESULT {"status":400,"errors":"undefined"}""",
                // Model validation writes its errors in every set-up.
                """RESULT {"status":400,"errors":["file"]}""",
                """RESULT {"status":201}""",
            ],
            output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }

    /// <summary>Code of a caller's own, under the repository's strict options (exactOptionalPropertyTypes among them).</summary>
    private const string Caller = """
        import type { HttpValidationProblemDetails } from "./schema";

        export function fields(problem: HttpValidationProblemDetails): string[] { return Object.keys(problem.errors ?? {}); }
        """;

    [TypeScriptFact]
    public void Code_That_Checks_The_Errors_Type_Checks()
    {
        TypeScriptCheck.AssertTypeChecks(Files.Value.Select(f => (f.RelativePath, f.Contents)).Append(("caller.ts", Caller)));
    }
}
