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

    private const string Script = """
        import { createResultsClient } from "./rest-client";
        import { adapter } from "./recorder";

        const api = createResultsClient(adapter);

        async function main() {
            const calls = [
                () => api.ok(),
                () => api.gone(),
                () => api.empty(),
                () => api.made(),
                () => api.missing(),
                () => api.conflict(),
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

        Assert.Equal(6, results.Count);
        Assert.Equal("null", results[0].GetRawText());
        Assert.Equal("null", results[1].GetRawText());
        Assert.Equal("null", results[2].GetRawText());
        Assert.Equal("""["Made"]""", results[3].GetRawText());
        Assert.Equal(404, results[4].GetProperty("status").GetInt32());
        Assert.Equal(404, results[4].GetProperty("body").GetProperty("status").GetInt32());
        Assert.Equal(409, results[5].GetProperty("status").GetInt32());
        Assert.Equal(409, results[5].GetProperty("body").GetProperty("status").GetInt32());
    }
}
