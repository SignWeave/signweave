using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #354 in the TypeScript family, against <see cref="UnannotatedBackend"/>, the backend of the
/// .NET client's test of the same name: a member without nullable annotations may be
/// <c>null</c>, and a null the caller gives is accepted.
/// </summary>
public sealed class UnannotatedMemberRoundTripTests
{
    private static readonly Lazy<IReadOnlyList<EmittedFile>> Files = new(() => RecordedRequests.Generate(InlineBackend.Compile(UnannotatedBackend.Source)));

    private const string Script = """
        import { createMemosClient } from "./rest-client";
        import { adapter } from "./recorder";

        async function main(): Promise<void> {
            const client = createMemosClient(adapter);
            await client.echo({ id: 1, plain: null, leftOut: null, next: null, tags: null, seeded: null, title: "t" });
            await client.echo({ id: 2, plain: "p", leftOut: "l", next: null, tags: ["a"], title: "t" });
            // The recorder answers with an array, which is no string; only the request matters here.
            await client.search({ text: null, tags: null, scope: "all" }).catch(() => undefined);
        }

        void main();
        """;

    [Fact]
    public void A_Member_Without_Annotations_May_Be_Null()
    {
        var schema = Files.Value.Single(f => f.RelativePath == "schema.ts").Contents;

        Assert.Contains(
            "export interface Memo {\n    id: number;\n    plain: string | null;\n    leftOut?: string | null;\n    next: Memo | null;\n    tags: string[] | null;\n    seeded: string | null;\n    title: string;\n}\n",
            schema, StringComparison.Ordinal);
    }

    [TypeScriptFact]
    public async Task A_Null_Is_Accepted()
    {
        var requests = RecordedRequests.Record(Files.Value, Script);
        await using var backend = await InlineBackend.HostAsync(UnannotatedBackend.Source);

        var answers = new List<string>();
        foreach (var request in requests)
            answers.Add(await backend.SendAsync(request.Method, request.Url, request.Body));

        Assert.Equal(
            [
                """200 {"id":1,"plain":null,"next":null,"tags":null,"seeded":null,"title":"t"}""",
                """200 {"id":2,"plain":"p","leftOut":"l","next":null,"tags":["a"],"seeded":"seed","title":"t"}""",
                "200 none|none|all",
            ],
            answers);
    }
}
