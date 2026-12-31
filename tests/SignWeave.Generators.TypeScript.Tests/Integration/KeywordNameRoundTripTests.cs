using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #243: names of the backend that TypeScript reserves. The backend is
/// <see cref="InlineBackends.Keywords"/>, the one the .NET client's test of the same name hosts;
/// the three types TypeScript cannot call so (<c>class</c>, <c>enum</c>, <c>switch</c>) are
/// renamed for the TypeScript target there, as the refusal for such a name says (#243). A
/// parameter gets a trailing underscore, a type parameter too; a property, an enum member and a
/// method keep their names, which are keys in TypeScript. What is sent is the backend's names.
/// </summary>
public sealed class KeywordNameRoundTripTests
{
    private static readonly Lazy<IReadOnlyList<EmittedFile>> Files = new(() => RecordedRequests.Generate(InlineBackend.Compile(InlineBackends.Keywords)));

    private const string Script = """
        import { createeventClient } from "./rest-client";
        import { adapter } from "./recorder";
        import { long } from "./schema";
        import type { Branch, Choice, KlassInput, params, structInput } from "./schema";

        async function main(): Promise<void> {
            const client = createeventClient(adapter);
            const choice: Choice = "class";
            const struct: structInput = { namespace: "n", int: 1, enum: choice, await: "a", long: long.short, readonly: "default" };
            await client.return(struct);
            await client.while(7, "a b", { default: "event", null: "x", foreach: [1, 2] });
            const branch: Branch = { case: 2, break: "b", sizeof: { typeof: 3 } };
            await client.for(branch);
            await client.if({ continue: "c", do: 4 });
            await client.is({ const: "k", uint: 5 });
            const params: params<KlassInput> = { out: { public: "p", new: 1, default: "var" }, ref: [{ new: 2 }] };
            await client.using(params);
        }

        void main();
        """;

    private static string Schema => Files.Value.Single(f => f.RelativePath == "schema.ts").Contents;

    [Fact]
    public void A_Type_Parameter_Gets_A_Trailing_Underscore_Where_TypeScript_Reserves_Its_Name()
        => Assert.Contains("export interface params<in_> {\n    out: in_;\n    ref: in_[];\n}\n", Schema, StringComparison.Ordinal);

    [Fact]
    public void Properties_And_Enum_Members_Keep_The_Names_Of_The_Backend()
    {
        Assert.Contains("export interface Klass {\n    public: string | null;\n    new: number;\n    default: Choice;\n}\n", Schema, StringComparison.Ordinal);
        Assert.Contains("export type Choice = \"default\" | \"class\" | \"event\" | \"await\" | \"var\" | \"record\";", Schema, StringComparison.Ordinal);
        Assert.Contains("export const long = {\n    short: 1,\n", Schema, StringComparison.Ordinal);
    }

    [TypeScriptFact]
    public async Task What_Is_Sent_Has_The_Names_Of_The_Backend()
    {
        var requests = RecordedRequests.Record(Files.Value, Script);
        await using var backend = await InlineBackend.HostAsync(InlineBackends.Keywords);

        var answers = new List<string>();
        foreach (var request in requests)
        {
            var answer = request.Form.Count == 0
                ? await backend.SendAsync(request.Method, request.Url, request.Body)
                : string.Join(" ", await request.SendAsync(backend.Http));
            answers.Add($"{request.Method} {request.Url} → {answer}");
        }

        Assert.Equal(
            [
                """POST /api/kw/echo → 200 {"namespace":"n","int":1,"enum":"class","await":"a","long":1,"readonly":"default"}""",
                "GET /api/kw/7/a%20b?default=event&null=x&foreach=1&foreach=2 → 200 [\"while 7 a b event x 1+2\"]",
                "GET /api/kw/q?case=2&break=b&sizeof.typeof=3 → 200 [\"for 2 b 3\"]",
                "POST /api/kw/form → if c 4",
                "POST /api/kw/plain → is k 5",
                """POST /api/kw/generic → 200 {"out":{"public":"p","new":1,"default":"var"},"ref":[{"public":null,"new":2,"default":"class"}]}""",
            ],
            answers);
    }
}
