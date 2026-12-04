using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #307 for the TypeScript client: the statuses an API convention declares are arms of the
/// operation. The backend is <see cref="ApiConventionBackends.Main"/>; what ApiExplorer lists for
/// it is pinned by <c>ApiConventionTests</c> in the .NET generator's tests.
/// </summary>
public sealed class ApiConventionRoundTripTests
{
    private static readonly Lazy<IReadOnlyList<EmittedFile>> Files = new(() => RecordedRequests.Generate(InlineBackend.Compile(ApiConventionBackends.Main)));

    private static readonly Lazy<IReadOnlyList<EmittedFile>> ValidatedFiles = new(() => RecordedRequests.Generate(InlineBackend.Compile(ApiConventionBackends.Main), validationArm: true));

    [Fact]
    public void The_Client_Has_The_Arms_Of_The_Convention()
    {
        var client = Files.Value.First(f => f.RelativePath == "rest-client.ts").Contents;

        // DefaultApiConventions.Post: 201 and 400, next to the 200 of the return type.
        Assert.Contains("post(body: Item, options?: RequestOptions): Promise<ApiResponse<200, Item> | ApiResponse<201, Item> | ApiResponseOptionalBody<400, ProblemDetails> | UnexpectedResponse>;", client);
        // DefaultApiConventions.Update: 204 without a body, 400 and 404.
        Assert.Contains("update(id: number, body: Item, options?: RequestOptions): Promise<ApiResponse<200, Item> | ApiResponseNoBody<204> | ApiResponseOptionalBody<400, ProblemDetails> | ApiResponseOptionalBody<404, ProblemDetails> | UnexpectedResponse>;", client);
        // A 202 without a type: the success body, which may be absent.
        Assert.Contains("kickOff(id: number, options?: RequestOptions): Promise<ApiResponse<200, Item> | ApiResponseOptionalBody<202, Item> | UnexpectedResponse>;", client);
        // The backend's own convention, with a typed 201 and the controller's error type.
        Assert.Contains("stamp(id: number, options?: RequestOptions): Promise<ApiResponse<200, Item> | ApiResponse<201, Receipt> | UnexpectedResponse>;", client);
        Assert.Contains("lookup(id: number, options?: RequestOptions): Promise<ApiResponse<200, Item> | ApiResponseOptionalBody<404, ErrorInfo> | UnexpectedResponse>;", client);
        // An untyped result takes no arm of the convention: any success status, as without one.
        Assert.Contains("delete(id: number, options?: RequestOptions): Promise<ApiResponseOptionalBody<SuccessStatus, unknown> | UnexpectedResponse>;", client);
        Assert.Contains("putUntyped(id: number, body: Item, options?: RequestOptions): Promise<ApiResponseOptionalBody<SuccessStatus, unknown> | UnexpectedResponse>;", client);
        // No [ApiController]: no convention.
        Assert.Contains("get(id: number, options?: RequestOptions): Promise<ApiResponse<200, Item> | UnexpectedResponse>;", client);
    }

    [Fact]
    public void The_Convention_s_400_Is_The_ValidationProblemDetails_Of_The_Automatic_Validation()
    {
        var client = ValidatedFiles.Value.First(f => f.RelativePath == "rest-client.ts").Contents;

        Assert.Contains("post(body: Item, options?: RequestOptions): Promise<ApiResponse<200, Item> | ApiResponse<201, Item> | ApiResponseOptionalBody<400, ValidationProblemDetails> | UnexpectedResponse>;", client);
    }

    private const string Script = """
        import { createAnnotatedClient, createDefaultClient, createOwnClient } from "./rest-client";
        import { adapter } from "./recorder";
        import { expectStatus, ok } from "./runtime/http-adapter";

        const api = createDefaultClient(adapter);
        const own = createOwnClient(adapter);
        const annotated = createAnnotatedClient(adapter);

        async function main() {
            const calls = [
                () => expectStatus(api.post({ Id: 7 }), 201),
                () => ok(api.post({ Id: 8 })),
                () => api.update(7, { Id: 7 }),
                // Accepted() with and without a value.
                () => own.kickOff(0),
                () => own.kickOff(3),
                // An untyped action succeeds with the status its code answers.
                () => expectStatus(api.delete(1), 204),
                () => ok(api.putUntyped(1, { Id: 5 })),
                // The same for annotations without a type, and a 204 has no body.
                () => annotated.kickOff(0),
                () => annotated.save(1),
            ];
            for (const call of calls) {
                // The recording run answers 200, which expectStatus() refuses; only the replayed run counts.
                try { console.log("RESULT " + JSON.stringify((await call()) ?? null)); }
                catch (error) { console.log("RESULT " + JSON.stringify({ thrown: String(error) })); }
            }
        }
        main();
        """;

    [TypeScriptFact]
    public async Task The_Client_Reads_What_The_Actions_Under_A_Convention_Answer()
    {
        // The client reads the property names as they are written in C#, and so does the backend here.
        await using var backend = await InlineBackend.HostAsync(
            ApiConventionBackends.Main,
            configure: services => Microsoft.Extensions.DependencyInjection.OptionsServiceCollectionExtensions.Configure<Microsoft.AspNetCore.Mvc.JsonOptions>(services, o => o.JsonSerializerOptions.PropertyNamingPolicy = null));

        var results = await ReplayedResponses.RoundTripAsync(Files.Value, Script, backend.Http);

        Assert.Equal(9, results.Count);
        // Before #307 the 201 was an unexpected response: the operation declared 200 only.
        Assert.Equal("""{"status":201,"body":{"Id":7}}""", results[0].GetRawText());
        Assert.Equal("""{"Id":8}""", results[1].GetRawText());
        Assert.Equal("""{"status":204}""", results[2].GetRawText());
        Assert.Equal("""{"status":202}""", results[3].GetRawText());
        Assert.Equal("""{"status":202,"body":{"Id":3}}""", results[4].GetRawText());
        Assert.Equal("""{"status":204}""", results[5].GetRawText());
        Assert.Equal("""{"Id":5}""", results[6].GetRawText());
        Assert.Equal("""{"status":202}""", results[7].GetRawText());
        Assert.Equal("""{"status":204}""", results[8].GetRawText());
    }

    private const string ValidationScript = """
        import { createDefaultClient } from "./rest-client";
        import type { Item } from "./schema";
        import { adapter } from "./recorder";
        import { expectStatus } from "./runtime/http-adapter";

        const api = createDefaultClient(adapter);

        async function main() {
            // No body at all: the framework refuses it with the errors of the validation.
            try {
                const r = await expectStatus(api.post(null as unknown as Item), 400);
                console.log("RESULT " + JSON.stringify(Object.keys(r.body?.errors ?? {}).length > 0));
            } catch (error) {
                console.log("RESULT " + JSON.stringify({ thrown: String(error) }));
            }
        }
        main();
        """;

    [TypeScriptFact]
    public async Task The_Client_Reads_The_Errors_Of_The_Convention_s_400()
    {
        await using var backend = await InlineBackend.HostAsync(ApiConventionBackends.Main);

        var results = await ReplayedResponses.RoundTripAsync(ValidatedFiles.Value, ValidationScript, backend.Http);

        Assert.Equal("true", Assert.Single(results).GetRawText());
    }
}
