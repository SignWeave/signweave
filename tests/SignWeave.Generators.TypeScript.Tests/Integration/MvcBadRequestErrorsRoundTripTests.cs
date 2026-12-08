using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #351: a <c>BadRequest()</c> of MVC that an <c>ActionResult&lt;T&gt;</c> action answers arrives
/// in the arm of model validation as a problem without <c>errors</c>, written by MVC's client
/// error mapping in every set-up; so does <c>Problem(statusCode: 400)</c>, in an arm an annotation types as <c>ValidationProblemDetails</c>. The client has the member optional in
/// <c>ValidationProblemDetails</c>; against a hosted backend.
/// </summary>
public sealed class MvcBadRequestErrorsRoundTripTests
{
    private static IReadOnlyList<EmittedFile> Generate(string setup)
        => RecordedRequests.Generate(InlineBackend.Compile(MvcBadRequestBackends.Lanterns(setup)), validationArm: true);

    private static readonly Lazy<IReadOnlyList<EmittedFile>> Files = new(() => Generate(MvcBadRequestBackends.Neither));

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
            for (const title of ["taken", null as unknown as string]) {
                const r = await lanterns.add({ id: 1, title });
                if (!r.unexpected && r.status === 400) {
                    // Optional: the caller checks it.
                    const errors = r.body?.errors;
                    console.log("RESULT " + JSON.stringify({ status: r.status, title: r.body?.title ?? "none", fields: errors == null ? "none" : Object.keys(errors) }));
                } else console.log("RESULT " + JSON.stringify({ status: r.status }));
            }
            for (const title of ["taken", null as unknown as string]) {
                const r = await lanterns.check({ id: 1, title });
                if (!r.unexpected && r.status === 400) {
                    const errors = r.body?.errors;
                    console.log("RESULT " + JSON.stringify({ status: r.status, title: r.body?.title ?? "none", fields: errors == null ? "none" : Object.keys(errors) }));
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
    public void Without_Such_An_Action_The_Errors_Stay_Required()
        => Assert.Contains(
            "    errors: { [key: string]: string[] };\n",
            Interface(RecordedRequests.Generate(InlineBackend.Compile(MvcBadRequestBackends.WithoutThem(MvcBadRequestBackends.Neither)), validationArm: true), "ValidationProblemDetails"),
            StringComparison.Ordinal);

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

    [TypeScriptTheory]
    [InlineData(MvcBadRequestBackends.Neither, "Bad Request")]
    [InlineData(MvcBadRequestBackends.PagesWithProblemDetails, "Bad Request")]
    // SuppressMapClientErrors is not read: the arm is the same, its body optional, and the empty
    // answer arrives in it without one.
    [InlineData(MvcBadRequestBackends.MappingSuppressed, "none")]
    public async Task The_BadRequest_Arrives_Without_Errors_And_Model_Validations_With_Them(string setup, string title)
    {
        await using var backend = await InlineBackend.HostAsync(MvcBadRequestBackends.Lanterns(setup));

        var results = await ReplayedResponses.RoundTripAsync(Files.Value, Script, backend.Http);

        Assert.Equal(
            [
                $$"""{"status":400,"title":"{{title}}","fields":"none"}""",
                """{"status":400,"title":"One or more validation errors occurred.","fields":["Title"]}""",
                // Problem(statusCode: 400) under an annotation of ValidationProblemDetails.
                """{"status":400,"title":"Taken","fields":"none"}""",
                """{"status":400,"title":"One or more validation errors occurred.","fields":["Title"]}""",
            ],
            results.Select(r => r.GetRawText()));
    }
}
