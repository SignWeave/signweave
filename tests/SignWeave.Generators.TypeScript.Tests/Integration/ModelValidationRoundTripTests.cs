using System.Text.Json;
using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #214, ADR 0035, for the TypeScript client: the automatic 400 of <c>[ApiController]</c> is an
/// arm of every operation whose request model binding can refuse. The backend is
/// <see cref="InlineBackends.ModelValidation"/>; what the framework answers is pinned by
/// <c>ModelValidationResponseTests</c> in the .NET generator's tests.
/// </summary>
public sealed class ModelValidationRoundTripTests
{
    private const string Catch = "{ status: number; body: string; json?: unknown; unexpected: true }";

    // The backend's enum is a number on the wire, which schema.ts declares as a `const enum`; the
    // compiler refuses that under erasableSyntaxOnly, which is not what these tests are about.
    private static readonly Lazy<IReadOnlyList<EmittedFile>> Files = new(()
        => RecordedRequests.Generate(InlineBackend.Compile(InlineBackends.ModelValidation), validationArm: true)
            .Select(file => new EmittedFile(file.RelativePath, file.Contents.Replace("export const enum", "export declare const enum")))
            .ToList());

    private static string Client(IReadOnlyList<EmittedFile> files) => files.First(f => f.RelativePath == "rest-client.ts").Contents;

    private static readonly Lazy<IReadOnlyList<EmittedFile>> AllFiles = new(()
        => RecordedRequests.Generate(
            InlineBackend.Compile(InlineBackends.ModelValidation),
            SignWeave.Config.ConfigLoader.Parse("responses:\n  invalidModelState: all"),
            validationArm: true));

    [Fact]
    public void With_All_An_Operation_That_Only_Converts_A_Value_Has_The_400_Arm_Too()
    {
        var client = Client(AllFiles.Value);

        Assert.Contains(
            "number(n: number, options?: RequestOptions): Promise<{ status: 200; body: string[]; unexpected?: false } "
            + $"| {{ status: 400; body?: ValidationProblemDetails; unexpected?: false }} | {Catch}>;",
            client);
        Assert.Contains($"named(name: string, options?: RequestOptions): Promise<{{ status: 200; body: string[]; unexpected?: false }} | {{ status: 400;", client);
        Assert.Contains("typed(id: number, options?: RequestOptions): Promise<string[]>;", client);
    }

    [Fact]
    public void By_Default_An_Operation_Whose_Request_Is_Validated_Has_The_400_Arm()
    {
        var client = Client(Files.Value);

        Assert.Contains(
            "needed(q: string, options?: RequestOptions): Promise<{ status: 200; body: string[]; unexpected?: false } "
            + $"| {{ status: 400; body?: ValidationProblemDetails; unexpected?: false }} | {Catch}>;",
            client);
        Assert.Contains(
            "body(body: Item, options?: RequestOptions): Promise<{ status: 200; body: string[]; unexpected?: false } "
            + $"| {{ status: 400; body?: ValidationProblemDetails; unexpected?: false }} | {Catch}>;",
            client);
        Assert.Contains("case 400: { const __body = await tryReadJson<ValidationProblemDetails>(response);", client);
        // Nothing to refuse: the value itself.
        Assert.Contains("none(options?: RequestOptions): Promise<string[]>;", client);
        Assert.Contains("text(q: string | null, options?: RequestOptions): Promise<string[]>;", client);
        Assert.Contains("typed(id: number, options?: RequestOptions): Promise<string[]>;", client);
        // Only converted from text, or a text of the route: no arm by default.
        Assert.Contains("number(n: number, options?: RequestOptions): Promise<string[]>;", client);
        Assert.Contains("at(id: number, options?: RequestOptions): Promise<string[]>;", client);
        Assert.Contains("named(name: string, options?: RequestOptions): Promise<string[]>;", client);
        // An arm of the action for 400 with another body shares the status: either body.
        Assert.Contains("{ status: 400; kind: \"ValidationProblemDetails\"; body: ValidationProblemDetails; unexpected?: false } | { status: 400; kind: \"Item\"; body: Item; unexpected?: false } | { status: 400; kind?: undefined; body?: undefined; unexpected?: false }", client);
    }

    [Fact]
    public void ValidationProblemDetails_Is_A_Type_Of_The_Schema()
    {
        var schema = Files.Value.First(f => f.RelativePath == "schema.ts").Contents;

        Assert.Contains("export interface ValidationProblemDetails {", schema);
        Assert.Contains("errors: { [key: string]: string[] };", schema);
    }

    [Fact]
    public void With_A_Global_400_The_Body_Is_The_Union_Of_Both()
    {
        var files = RecordedRequests.Generate(
            InlineBackend.Compile(InlineBackends.ModelValidation + """

                public sealed record ErrorInfo(string Code);

                public static class Startup
                {
                    public static void Configure(Microsoft.Extensions.DependencyInjection.IServiceCollection services)
                        => Microsoft.Extensions.DependencyInjection.MvcServiceCollectionExtensions.AddControllers(
                            services, options => options.Filters.Add(new ProducesResponseTypeAttribute(typeof(ErrorInfo), 400)));
                }
                """),
            validationArm: true);

        Assert.Contains("{ status: 400; kind: \"ValidationProblemDetails\"; body: ValidationProblemDetails; unexpected?: false } | { status: 400; kind: \"ErrorInfo\"; body: ErrorInfo; unexpected?: false } | { status: 400; kind?: undefined; body?: undefined; unexpected?: false }", Client(files));
        Assert.Contains($"none(options?: RequestOptions): Promise<{{ status: 200; body: string[]; unexpected?: false }} | {{ status: 400; body?: ErrorInfo; unexpected?: false }} | {Catch}>;", Client(files));
    }

    private const string Script = """
        import { createCheckedClient } from "./rest-client";
        import { ApiError } from "./runtime/http-adapter";
        import { adapter } from "./recorder";

        const api = createCheckedClient(adapter);

        async function main() {
            const calls = [
                () => api.needed(""),
                () => api.needed("a"),
                () => api.ranged(9),
                () => api.body(null as never),
                () => api.body({ Id: 7 }),
                // The action's own 400 has another body: the arm holds either.
                () => api.own(null as never),
                () => api.own({ Id: 0 }),
            ];
            for (const call of calls) {
                const r = await call();
                // After the catch-all arm is ruled out, the status narrows the body.
                const body = !r.unexpected && r.status === 400 ? r.body : undefined;
                const errors = body !== undefined && "errors" in body ? Object.keys(body.errors as object) : null;
                console.log("RESULT " + JSON.stringify({ result: r, errors }));
            }
            // Not validated, only converted: a wrong value is a status the method throws for.
            try {
                await api.number(1.5);
                console.log("RESULT " + JSON.stringify({ thrown: null }));
            } catch (e) {
                console.log("RESULT " + JSON.stringify({ thrown: e instanceof ApiError ? e.status : String(e) }));
            }
        }
        main();
        """;

    [TypeScriptFact]
    public async Task The_Automatic_400_Arrives_In_The_Arm_With_Its_Errors()
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.ModelValidation);

        var results = await ReplayedResponses.RoundTripAsync(Files.Value, Script, backend.Http);

        Assert.Equal(8, results.Count);
        var arms = results.Take(7).ToList();
        Assert.All(arms, r => Assert.False(r.GetProperty("result").TryGetProperty("unexpected", out _), r.GetRawText()));
        Assert.Equal([400, 200, 400, 400, 200, 400, 400], arms.Select(r => r.GetProperty("result").GetProperty("status").GetInt32()));
        Assert.Equal(["q"], Errors(arms[0]));
        Assert.Equal(JsonValueKind.Null, arms[1].GetProperty("errors").ValueKind);
        Assert.Equal(["n"], Errors(arms[2]));
        Assert.Contains("item", Errors(arms[3]));
        // The framework's ValidationProblemDetails and the action's own Item, in one arm.
        Assert.Contains("item", Errors(arms[5]));
        Assert.Equal(JsonValueKind.Null, arms[6].GetProperty("errors").ValueKind);
        Assert.Equal(0, arms[6].GetProperty("result").GetProperty("body").GetProperty("id").GetInt32());
        Assert.Equal(400, results[7].GetProperty("thrown").GetInt32());
    }

    /// <summary>#240: the required text of a header, which gives the operation its arm, is a parameter the caller fills.</summary>
    [TypeScriptFact]
    public async Task A_Required_Header_Is_A_Parameter_And_Its_Refusal_The_Arm()
    {
        const string Headers = """
            import { createCheckedClient } from "./rest-client";
            import { adapter } from "./recorder";

            const api = createCheckedClient(adapter);

            async function main() {
                for (const token of [" ", "t"]) {
                    const r = await api.neededHeader(token);
                    const body = !r.unexpected && r.status === 400 ? r.body : undefined;
                    console.log("RESULT " + JSON.stringify({ result: r, errors: body === undefined ? null : Object.keys(body.errors) }));
                }
            }
            main();
            """;
        await using var backend = await InlineBackend.HostAsync(InlineBackends.ModelValidation);

        var results = await ReplayedResponses.RoundTripAsync(Files.Value, Headers, backend.Http);

        Assert.Equal([400, 200], results.Select(r => r.GetProperty("result").GetProperty("status").GetInt32()));
        Assert.Equal(["token"], Errors(results[0]));
        Assert.Equal("NeededHeader t", results[1].GetProperty("result").GetProperty("body")[0].GetString());
    }

    private static string[] Errors(JsonElement result)
        => result.GetProperty("errors").EnumerateArray().Select(e => e.GetString()!).ToArray();
}
