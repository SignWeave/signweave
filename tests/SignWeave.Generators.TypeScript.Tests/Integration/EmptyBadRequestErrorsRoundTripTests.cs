using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #345: with status code pages that write ProblemDetails, an empty 400 of the action arrives in
/// the arm of model validation as a problem without <c>errors</c>. The client has the member
/// optional in <c>ValidationProblemDetails</c> (the interface has the members of its bases;
/// <c>HttpValidationProblemDetails</c> is emitted where an operation names it); against a hosted
/// backend.
/// </summary>
public sealed class EmptyBadRequestErrorsRoundTripTests
{
    private static IReadOnlyList<EmittedFile> Generate(string setup)
        => RecordedRequests.Generate(InlineBackend.Compile(EmptyBadRequestBackends.Lanterns(setup)), validationArm: true);

    private static readonly Lazy<IReadOnlyList<EmittedFile>> Files = new(() => Generate(EmptyBadRequestBackends.PagesWithProblemDetails));

    private static string Interface(IReadOnlyList<EmittedFile> files, string name)
    {
        var schema = files.Single(f => f.RelativePath == "schema.ts").Contents;
        var start = schema.IndexOf($"export interface {name} {{", StringComparison.Ordinal);
        Assert.True(start >= 0, $"schema.ts has no interface {name}");
        return schema[start..(schema.IndexOf("\n}", start, StringComparison.Ordinal) + 2)];
    }

    private const string Script = """
        import { createLanternsClient } from "./rest-client";
        import { adapter } from "./recorder";

        const lanterns = createLanternsClient(adapter);

        async function main(): Promise<void> {
            for (const title of ["dim", null as unknown as string]) {
                const r = await lanterns.add({ id: 1, title });
                if (!r.unexpected && r.status === 400) {
                    // Optional: the caller checks it.
                    const errors = r.body?.errors;
                    console.log("RESULT " + JSON.stringify({ status: r.status, title: r.body?.title, fields: errors == null ? "none" : Object.keys(errors) }));
                } else console.log("RESULT " + JSON.stringify({ status: r.status }));
            }
        }

        void main();
        """;

    [Fact]
    public void The_Errors_Of_The_Validation_Problem_Are_Optional_And_The_Arm_Stays()
    {
        Assert.Contains("    errors?: { [key: string]: string[] };\n", Interface(Files.Value, "ValidationProblemDetails"), StringComparison.Ordinal);
        var restClient = Files.Value.Single(f => f.RelativePath == "rest-client.ts").Contents;
        Assert.Contains("ApiResponseOptionalBody<400, ValidationProblemDetails>", restClient, StringComparison.Ordinal);
    }

    [Fact]
    public void Without_Status_Code_Pages_The_Errors_Stay_Required()
        => Assert.Contains("    errors: { [key: string]: string[] };\n", Interface(Generate(EmptyBadRequestBackends.Neither), "ValidationProblemDetails"), StringComparison.Ordinal);

    /// <summary>Code of a caller's own, under the repository's strict options (exactOptionalPropertyTypes among them).</summary>
    private const string Caller = """
        import type { ValidationProblemDetails } from "./schema";

        export function countOptional(problem: { errors?: { [key: string]: string[] } }): number { return Object.keys(problem.errors ?? {}).length; }
        export function count(problem: ValidationProblemDetails): number { return countOptional(problem); }
        export function narrowed(problem: ValidationProblemDetails): number { return problem.errors !== undefined ? Object.keys(problem.errors).length : 0; }
        """;

    [TypeScriptFact]
    public void Code_That_Reads_The_Optional_Errors_Type_Checks()
        => TypeScriptCheck.AssertTypeChecks(Files.Value.Select(f => (f.RelativePath, f.Contents)).Append(("caller.ts", Caller)));

    [TypeScriptFact]
    public async Task The_Empty_400_Arrives_Without_Errors_And_Model_Validations_With_Them()
    {
        await using var backend = await InlineBackend.HostAsync(EmptyBadRequestBackends.Lanterns(EmptyBadRequestBackends.PagesWithProblemDetails));

        var results = await ReplayedResponses.RoundTripAsync(Files.Value, Script, backend.Http);

        Assert.Equal(
            [
                """{"status":400,"title":"Bad Request","fields":"none"}""",
                """{"status":400,"title":"One or more validation errors occurred.","fields":["Title"]}""",
            ],
            results.Select(r => r.GetRawText()));
    }
}
