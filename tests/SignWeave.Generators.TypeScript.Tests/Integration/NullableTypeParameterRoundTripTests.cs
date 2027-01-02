using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #320 and #477 in the TypeScript family, against
/// <see cref="InlineBackends.NullableTypeParameters"/>, the backend of the .NET client's test of
/// the same name: a nullable type argument has its <c>null</c> in the type, and a null the caller
/// gives arrives as one.
/// </summary>
public sealed class NullableTypeParameterRoundTripTests
{
    private static readonly Lazy<IReadOnlyList<EmittedFile>> Files = new(() => RecordedRequests.Generate(InlineBackend.Compile(InlineBackends.NullableTypeParameters)));

    private const string Script = """
        import { createSpansClient } from "./rest-client";
        import { adapter } from "./recorder";

        async function main(): Promise<void> {
            const client = createSpansClient(adapter);
            await client.days({ from: "2027-01-02", to: "2027-02-03" });
            await client.numbers({ from: 0, to: null });
            await client.window({ from: null, to: "2027-02-03" });
            await client.inherited({ from: 1, to: 2 });
            await client.search({ created: { from: "2027-01-02" }, count: { to: 3 } });
            await client.jsonNumbers({ from: null, to: 0 });
            await client.jsonTexts([{ from: null, to: "t" }]);
            await client.jsonMixed({ from: null, step: 4, steps: [5] });
        }

        void main();
        """;

    [Fact]
    public void A_Nullable_Type_Argument_Has_Its_Null()
    {
        var rest = Files.Value.Single(f => f.RelativePath == "rest-client.ts").Contents;

        Assert.Contains("    jsonNumbers(body: SpanInput<number | null>, options?: RequestOptions): Promise<ApiResponse<200, Span<number | null>>", rest, StringComparison.Ordinal);
        Assert.Contains("    jsonTexts(body: SpanInput<string | null>[], options?: RequestOptions): Promise<ApiResponse<200, Span<string | null>[]>", rest, StringComparison.Ordinal);
        Assert.Contains("    jsonWindow(body: WindowInput<number>, options?: RequestOptions): Promise<ApiResponse<200, Window<number>>", rest, StringComparison.Ordinal);
    }

    [Fact]
    public void A_Member_Inherited_From_A_Base_Of_A_Value_Type_Is_Not_Nullable()
    {
        var schema = Files.Value.Single(f => f.RelativePath == "schema.ts").Contents;

        Assert.Contains("export interface IntSpan {\n    from: number;\n    to: number;\n    note: string | null;\n}\n", schema, StringComparison.Ordinal);
    }

    [TypeScriptFact]
    public async Task What_Is_Sent_Arrives()
    {
        var requests = RecordedRequests.Record(Files.Value, Script);
        await using var backend = await InlineBackend.HostAsync(InlineBackends.NullableTypeParameters);

        var answers = new List<string>();
        foreach (var request in requests)
            answers.Add(await backend.SendAsync(request.Method, request.Url, request.Body));

        Assert.Equal(
            [
                """200 {"from":"2027-01-02","to":"2027-02-03"}""",
                """200 {"from":0,"to":null}""",
                """200 {"from":null,"to":"2027-02-03"}""",
                """200 {"note":null,"from":1,"to":2}""",
                """200 {"created":{"from":"2027-01-02","to":"0001-01-01"},"count":{"from":0,"to":3}}""",
                """200 {"from":null,"to":0}""",
                """200 [{"from":null,"to":"t"}]""",
                """200 {"from":null,"step":4,"steps":[5]}""",
            ],
            answers);
    }
}
