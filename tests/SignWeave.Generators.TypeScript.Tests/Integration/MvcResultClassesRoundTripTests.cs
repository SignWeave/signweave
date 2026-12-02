using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #205 for the TypeScript client: an action whose return type is a concrete MVC result class
/// is not typed as a body of that class. The backend is <see cref="InlineBackends.ResultClasses"/>;
/// what the framework answers is pinned by <c>MvcResultClassesTests</c> in the .NET generator's
/// tests.
/// </summary>
public sealed class MvcResultClassesRoundTripTests
{
    private static readonly Lazy<IReadOnlyList<EmittedFile>> Files = new(() => RecordedRequests.Generate(InlineBackend.Compile(InlineBackends.ResultClasses)));

    [Fact]
    public void A_Result_Class_Is_A_Status_Not_A_Body()
    {
        var client = Files.Value.First(f => f.RelativePath == "rest-client.ts").Contents;

        Assert.Contains("ok(options?: RequestOptions): Promise<ApiResponseNoBody<200> | UnexpectedResponse>;", client);
        Assert.Contains("gone(options?: RequestOptions): Promise<ApiResponseNoBody<204> | UnexpectedResponse>;", client);
        Assert.Contains("empty(options?: RequestOptions): Promise<ApiResponseNoBody<200> | UnexpectedResponse>;", client);
        // A value only the action knows: a body of no known type (#267), until an annotation says it.
        Assert.Contains("item(options?: RequestOptions): Promise<ApiResponseOptionalBody<200, unknown> | UnexpectedResponse>;", client);
        Assert.Contains("made(options?: RequestOptions): Promise<ApiResponse<201, string[]> | UnexpectedResponse>;", client);
        // An error status under [ApiController] has the ProblemDetails the framework writes.
        Assert.Contains("missing(options?: RequestOptions): Promise<ApiResponse<200, Item> | ApiResponseOptionalBody<404, ProblemDetails> | ", client);
    }

    [Fact]
    public void An_Operation_Whose_Only_Answer_Is_An_Error_Status_Returns_A_Result()
    {
        // #241: its only arm is the error status, received and not thrown. Since #292 every
        // method returns a result.
        var client = Files.Value.First(f => f.RelativePath == "rest-client.ts").Contents;

        Assert.Contains("removed(options?: RequestOptions): Promise<ApiResponseOptionalBody<404, ProblemDetails> | UnexpectedResponse>;", client);
        Assert.Contains("refused(options?: RequestOptions): Promise<ApiResponseOptionalBody<422, ProblemDetails> | UnexpectedResponse>;", client);
        Assert.Contains("removed(options?: RequestOptions): Promise<ApiResponseNoBody<404> | UnexpectedResponse>;", client);
        // An error class with a value: its body is unknown, not absent.
        Assert.Contains("bad(options?: RequestOptions): Promise<ApiResponseOptionalBody<400, unknown> | UnexpectedResponse>;", client);
    }

    private const string Script = """
        import { createPlainResultsClient, createResultsClient } from "./rest-client";
        import { adapter } from "./recorder";
        import { ok } from "./runtime/http-adapter";

        const api = createResultsClient(adapter);
        const plain = createPlainResultsClient(adapter);

        async function main() {
            const calls = [
                () => ok(api.ok()),
                // Not 200: the arm itself, so that the recording run, which answers 200, gets on.
                () => api.gone(),
                () => ok(api.empty()),
                () => api.made(),
                () => api.missing(),
                () => api.conflict(),
                () => api.removed(),
                () => api.refused(),
                () => plain.removed(),
                () => api.bad(),
                () => api.taken(),
            ];
            for (const call of calls) console.log("RESULT " + JSON.stringify((await call()) ?? null));
        }
        main();
        """;

    [TypeScriptFact]
    public async Task The_Client_Reads_What_A_Result_Class_Answers()
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.ResultClasses);

        var results = await ReplayedResponses.RoundTripAsync(Files.Value, Script, backend.Http);

        Assert.Equal(11, results.Count);
        Assert.Equal("null", results[0].GetRawText());
        Assert.Equal("""{"status":204}""", results[1].GetRawText());
        Assert.Equal("null", results[2].GetRawText());
        Assert.Equal("""{"status":201,"body":["Made"]}""", results[3].GetRawText());
        Assert.Equal(404, results[4].GetProperty("status").GetInt32());
        Assert.Equal(404, results[4].GetProperty("body").GetProperty("status").GetInt32());
        Assert.Equal(409, results[5].GetProperty("status").GetInt32());
        Assert.Equal(409, results[5].GetProperty("body").GetProperty("status").GetInt32());
        // An error status as the only answer is received, not thrown (#241).
        Assert.Equal(404, results[6].GetProperty("status").GetInt32());
        Assert.Equal(404, results[6].GetProperty("body").GetProperty("status").GetInt32());
        Assert.Equal(422, results[7].GetProperty("status").GetInt32());
        Assert.Equal(422, results[7].GetProperty("body").GetProperty("status").GetInt32());
        Assert.Equal("""{"status":404}""", results[8].GetRawText());
        // The value of an error class is the body, as text or as JSON (#241).
        Assert.Equal("""{"status":400,"body":"x"}""", results[9].GetRawText());
        Assert.Equal("""{"status":409,"body":{"id":6}}""", results[10].GetRawText());
    }
}
