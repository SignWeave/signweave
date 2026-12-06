using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #343: under <c>AddProblemDetails()</c> the typed validation problem of a controller action
/// arrives without <c>errors</c>. The client has the member optional in
/// <c>HttpValidationProblemDetails</c> and in MVC's <c>ValidationProblemDetails</c>, which keep
/// their shared shape; against a hosted backend.
/// </summary>
public sealed class ValidationProblemErrorsRoundTripTests
{
    private static IReadOnlyList<EmittedFile> Generate(string setup)
        => RecordedRequests.Generate(InlineBackend.Compile(ValidationProblemBackends.Lanterns(setup)), validationArm: true);

    private static readonly Lazy<IReadOnlyList<EmittedFile>> Files = new(() => Generate(ValidationProblemBackends.ProblemDetails));

    private static readonly Lazy<IReadOnlyList<EmittedFile>> WithPages = new(() => Generate(ValidationProblemBackends.PagesWithProblemDetails));

    private static string Interface(IReadOnlyList<EmittedFile> files, string name)
    {
        var schema = files.Single(f => f.RelativePath == "schema.ts").Contents;
        var start = schema.IndexOf($"export interface {name} {{", StringComparison.Ordinal);
        Assert.True(start >= 0, $"schema.ts has no interface {name}");
        return schema[start..(schema.IndexOf("\n}", start, StringComparison.Ordinal) + 2)];
    }

    private const string Script = """
        import { createLanternsClient, createPlainClient } from "./rest-client";
        import { adapter } from "./recorder";

        const lanterns = createLanternsClient(adapter);
        const plain = createPlainClient(adapter);

        async function main(): Promise<void> {
            const checked = await lanterns.check(0);
            if (!checked.unexpected && checked.status === 400) {
                // Optional: the caller checks it.
                const errors = checked.body?.errors;
                console.log("RESULT " + JSON.stringify({ status: checked.status, title: checked.body?.title, errors: errors === undefined ? "undefined" : errors }));
            } else console.log("RESULT " + JSON.stringify({ status: checked.status }));

            const relit = await lanterns.relight({ id: 1, title: null as unknown as string });
            if (!relit.unexpected && relit.status === 400 && relit.body !== undefined) {
                // Optional as well, and there: model validation's problem has its errors.
                console.log("RESULT " + JSON.stringify({ status: relit.status, fields: Object.keys(relit.body.errors ?? {}) }));
            } else console.log("RESULT " + JSON.stringify({ status: relit.status }));

            // Without [ApiController] the 400 has no body.
            const bare = await plain.check(0);
            console.log("RESULT " + JSON.stringify({ status: bare.status, body: !bare.unexpected && bare.status === 400 && bare.body === undefined ? "undefined" : "some" }));
        }

        void main();
        """;

    private const string MarkScript = """
        import { createLanternsClient } from "./rest-client";
        import { adapter } from "./recorder";

        const lanterns = createLanternsClient(adapter);

        async function main(): Promise<void> {
            for (const id of [0, 1]) {
                const marked = await lanterns.mark(id);
                if (!marked.unexpected && marked.status === 400) {
                    const errors = marked.body?.errors;
                    console.log("RESULT " + JSON.stringify({ status: marked.status, title: marked.body?.title, errors: errors === undefined ? "undefined" : errors }));
                } else console.log("RESULT " + JSON.stringify({ status: marked.status }));
            }
        }

        void main();
        """;

    /// <summary>Code of a caller's own, under the repository's strict options (exactOptionalPropertyTypes among them).</summary>
    private const string Caller = """
        import type { HttpValidationProblemDetails, ValidationProblemDetails } from "./schema";

        export function toHttp(problem: ValidationProblemDetails): HttpValidationProblemDetails { return problem; }
        export function toMvc(problem: HttpValidationProblemDetails): ValidationProblemDetails { return problem; }
        export function countOptional(problem: { errors?: { [key: string]: string[] } }): number { return Object.keys(problem.errors ?? {}).length; }
        export function count(problem: HttpValidationProblemDetails): number { return countOptional(problem); }
        export function narrowed(problem: HttpValidationProblemDetails): number { return problem.errors !== undefined ? Object.keys(problem.errors).length : 0; }
        export function documented(problem: ValidationProblemDetails): number { return Object.keys(problem.errors ?? {}).length; }
        """;

    [Fact]
    public void The_Errors_Are_Optional_And_Not_Null_In_Both_Types()
    {
        // Absent, never null on the wire.
        Assert.Contains("    errors?: { [key: string]: string[] };\n", Interface(Files.Value, "HttpValidationProblemDetails"), StringComparison.Ordinal);
        Assert.Contains("    errors?: { [key: string]: string[] };\n", Interface(Files.Value, "ValidationProblemDetails"), StringComparison.Ordinal);
    }

    [Fact]
    public void Without_AddProblemDetails_The_Errors_Stay_Required()
    {
        var files = Generate(ValidationProblemBackends.Without);

        Assert.Contains("    errors: { [key: string]: string[] };\n", Interface(files, "HttpValidationProblemDetails"), StringComparison.Ordinal);
        Assert.Contains("    errors: { [key: string]: string[] };\n", Interface(files, "ValidationProblemDetails"), StringComparison.Ordinal);
    }

    [Fact]
    public void Next_To_An_Empty_BadRequest_The_Arm_Is_The_Typed_Validation_Problem_Alone()
    {
        var client = WithPages.Value.Single(f => f.RelativePath == "rest-client.ts").Contents;

        Assert.Contains("    mark(id: number, options?: RequestOptions): Promise<ApiResponse<200, Lantern> | ApiResponseOptionalBody<400, HttpValidationProblemDetails> | UnexpectedResponse>;", client, StringComparison.Ordinal);
    }

    [TypeScriptTheory]
    [InlineData(ValidationProblemBackends.ProblemDetails)]
    [InlineData(ValidationProblemBackends.Without)]
    public void Code_That_Treats_The_One_As_The_Other_Type_Checks(string setup)
    {
        var files = setup == ValidationProblemBackends.ProblemDetails ? Files.Value : Generate(setup);

        TypeScriptCheck.AssertTypeChecks(files.Select(f => (f.RelativePath, f.Contents)).Append(("caller.ts", Caller)));
    }

    [TypeScriptFact]
    public async Task Each_Validation_Problem_Arrives_As_It_Is_Typed()
    {
        await using var backend = await InlineBackend.HostAsync(ValidationProblemBackends.Lanterns(ValidationProblemBackends.ProblemDetails));

        var results = await ReplayedResponses.RoundTripAsync(Files.Value, Script, backend.Http);

        Assert.Equal(
            [
                """{"status":400,"title":"One or more validation errors occurred.","errors":"undefined"}""",
                """{"status":400,"fields":["Title"]}""",
                """{"status":400,"body":"undefined"}""",
            ],
            results.Select(r => r.GetRawText()));
    }

    private const string LampScript = """
        import { createLampsClient } from "./rest-client";
        import { adapter } from "./recorder";

        const lamps = createLampsClient(adapter);

        async function main(): Promise<void> {
            for (const id of [0, 1]) {
                for (const r of [await lamps.bad(id), await lamps.check(id)]) {
                    if (!r.unexpected && r.status === 400 && r.kind === "HttpValidationProblemDetails") {
                        const errors = r.body.errors;
                        console.log("RESULT " + JSON.stringify({ kind: r.kind, errors: errors === undefined ? "undefined" : errors }));
                    } else if (!r.unexpected && r.status === 400 && r.kind === "Lamp") {
                        console.log("RESULT " + JSON.stringify({ kind: r.kind, shade: r.body.shade }));
                    } else console.log("RESULT " + JSON.stringify({ status: r.status }));
                }
            }
        }

        void main();
        """;

    [TypeScriptTheory]
    [InlineData(ValidationProblemBackends.ProblemDetails)]
    [InlineData(ValidationProblemBackends.Without)]
    public async Task Next_To_Another_Body_Each_Answer_Arrives_As_Its_Own_Kind(string setup)
    {
        // The validation problem the action writes as its value has its errors in every set-up,
        // and they tell it apart from the lamp; the typed validation problem is told apart by its
        // content type under AddProblemDetails(), by its errors without.
        var files = RecordedRequests.Generate(InlineBackend.Compile(ValidationProblemBackends.Lamps(setup)), validationArm: true);
        await using var backend = await InlineBackend.HostAsync(ValidationProblemBackends.Lamps(setup));

        var results = await ReplayedResponses.RoundTripAsync(files, LampScript, backend.Http);

        var typed = setup == ValidationProblemBackends.ProblemDetails ? "\"undefined\"" : """{"shade":["too dark"]}""";
        Assert.Equal(
            [
                """{"kind":"HttpValidationProblemDetails","errors":{"shade":["too dark"]}}""",
                $$"""{"kind":"HttpValidationProblemDetails","errors":{{typed}}}""",
                """{"kind":"Lamp","shade":"amber"}""",
                """{"kind":"Lamp","shade":"amber"}""",
            ],
            results.Select(r => r.GetRawText()));
    }

    [TypeScriptFact]
    public async Task Next_To_An_Empty_BadRequest_Both_Answers_Arrive_As_The_Typed_Validation_Problem()
    {
        await using var backend = await InlineBackend.HostAsync(ValidationProblemBackends.Lanterns(ValidationProblemBackends.PagesWithProblemDetails));

        var results = await ReplayedResponses.RoundTripAsync(WithPages.Value, MarkScript, backend.Http);

        Assert.Equal(
            [
                """{"status":400,"title":"One or more validation errors occurred.","errors":"undefined"}""",
                """{"status":400,"title":"Bad Request","errors":"undefined"}""",
            ],
            results.Select(r => r.GetRawText()));
    }
}
