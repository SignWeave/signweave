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

        Assert.DoesNotContain("unknown>", client);
        Assert.Contains("ok(options?: RequestOptions): Promise<void>;", client);
        Assert.Contains("gone(options?: RequestOptions): Promise<void>;", client);
        Assert.Contains("empty(options?: RequestOptions): Promise<void>;", client);
        // A value only the action knows: no body, until an annotation says it.
        Assert.Contains("item(options?: RequestOptions): Promise<void>;", client);
        Assert.Contains("made(options?: RequestOptions): Promise<string[]>;", client);
        // An error status under [ApiController] has the ProblemDetails the framework writes.
        Assert.Contains("missing(options?: RequestOptions): Promise<{ status: 200; body: Item; unexpected?: false } | { status: 404; body?: ProblemDetails; unexpected?: false } | ", client);
    }

    [Fact]
    public void An_Operation_Whose_Only_Answer_Is_An_Error_Status_Returns_A_Result()
    {
        // #241: a bare value is returned for a success only, so it would throw on every call.
        var client = Files.Value.First(f => f.RelativePath == "rest-client.ts").Contents;

        Assert.Contains("removed(options?: RequestOptions): Promise<{ status: 404; body?: ProblemDetails; unexpected?: false } | { status: number; body: string; json?: unknown; unexpected: true }>;", client);
        Assert.Contains("refused(options?: RequestOptions): Promise<{ status: 422; body?: ProblemDetails; unexpected?: false } | { status: number; body: string; json?: unknown; unexpected: true }>;", client);
        Assert.Contains("removed(options?: RequestOptions): Promise<{ status: 404; unexpected?: false } | { status: number; body: string; json?: unknown; unexpected: true }>;", client);
        // An error class with a value: its body is unknown, not absent.
        Assert.Contains("bad(options?: RequestOptions): Promise<{ status: 400; body?: unknown; unexpected?: false } | { status: number; body: string; json?: unknown; unexpected: true }>;", client);
    }

    private const string Script = """
        import { createPlainResultsClient, createResultsClient } from "./rest-client";
        import { adapter } from "./recorder";

        const api = createResultsClient(adapter);
        const plain = createPlainResultsClient(adapter);

        async function main() {
            const calls = [
                () => api.ok(),
                () => api.gone(),
                () => api.empty(),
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
        Assert.Equal("null", results[1].GetRawText());
        Assert.Equal("null", results[2].GetRawText());
        Assert.Equal("""["Made"]""", results[3].GetRawText());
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
