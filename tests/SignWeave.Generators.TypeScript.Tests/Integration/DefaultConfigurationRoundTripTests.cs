using System.Text.Json;
using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// The tests of the HTTP adapter runtime, of query objects and of URL values generate their
/// clients with <c>responses.invalidModelState: none</c>, because they are about what a client
/// sends. This round trip runs the same features with the default configuration, through the
/// adapter SignWeave ships, against a hosted <see cref="InlineBackends.DefaultShapes"/>: an
/// operation whose request is validated has the 400 arm (ADR 0035), the others return their value.
/// </summary>
public sealed class DefaultConfigurationRoundTripTests
{
    // The backend's enum is a number on the wire, which schema.ts declares as a `const enum`; the
    // compiler refuses that under erasableSyntaxOnly, which is not what this test is about.
    private static readonly Lazy<IReadOnlyList<EmittedFile>> Files = new(()
        => RecordedRequests.Generate(InlineBackend.Compile(InlineBackends.DefaultShapes), validationArm: true)
            .Select(file => new EmittedFile(file.RelativePath, file.Contents.Replace("export const enum", "export declare const enum")))
            .ToList());

    [Fact]
    public void The_Validated_Operations_Have_The_400_Arm_And_The_Others_Only_Their_Value()
    {
        var client = Files.Value.First(f => f.RelativePath == "rest-client.ts").Contents;

        Assert.Contains("upload(form: { file: Blob; title?: string | null | undefined }, options?: RequestOptions): Promise<ApiResponse<200, string[]> | ApiResponseOptionalBody<400, ValidationProblemDetails> | UnexpectedResponse>;", client);
        Assert.Contains("search(paging: Paging, options?: RequestOptions): Promise<ApiResponse<200, string[]> | ApiResponseOptionalBody<400, ValidationProblemDetails> | UnexpectedResponse>;", client);
        Assert.Contains("values(id: number, at: string, params: MixedValuesParams, options?: RequestOptions): Promise<ApiResponse<200, string[]> | UnexpectedResponse>;", client);
        Assert.Contains("byColour(colour: Colour, options?: RequestOptions): Promise<ApiResponse<200, string[]> | UnexpectedResponse>;", client);
    }

    private const string Script = """
        import { createMixedClient } from "./rest-client";
        import { Colour } from "./schema";
        import { adapter } from "./recorder";
        import { ok } from "./runtime/http-adapter";

        const api = createMixedClient(adapter);

        async function main() {
            const calls: (() => Promise<unknown>)[] = [
                () => api.search({ Page: 2, Text: "x" }),
                () => ok(api.values(5, "2024-01-02", { key: "6f9619ff-8b86-d011-b42d-00c04fc964ff", flag: true })),
                () => ok(api.byColour(Colour.Green)),
                // The recorder cannot carry a Blob to the test, so the backend gets a form
                // without its file and refuses it: the answer arrives in the 400 arm.
                () => api.upload({ file: new Blob(["hello"]), title: "T" }),
            ];
            for (const call of calls) console.log("RESULT " + JSON.stringify(await call()));
        }
        main();
        """;

    [TypeScriptFact]
    public async Task Every_Answer_Arrives_As_The_Default_Configuration_Types_It()
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.DefaultShapes);

        var results = await ReplayedResponses.RoundTripAsync(Files.Value, Script, backend.Http);

        Assert.Equal(4, results.Count);
        // A query object: its 200 arm.
        Assert.Equal("""{"status":200,"body":["Search 2 x"]}""", results[0].GetRawText());
        // URL values and an enum behind a constraint: the value, through ok().
        Assert.Equal("""["Values 5 2024-01-02 6f9619ff-8b86-d011-b42d-00c04fc964ff True"]""", results[1].GetRawText());
        Assert.Equal("""["ByColour Green"]""", results[2].GetRawText());
        // The refused form: the 400 arm, with the field the framework misses.
        Assert.Equal(400, results[3].GetProperty("status").GetInt32());
        Assert.Equal(JsonValueKind.Array, results[3].GetProperty("body").GetProperty("errors").GetProperty("file").ValueKind);
    }
}
