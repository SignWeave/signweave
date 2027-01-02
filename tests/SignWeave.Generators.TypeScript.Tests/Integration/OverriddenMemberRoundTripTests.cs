using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// Query and form objects that override a member of their base or hide it, in the TypeScript
/// family, against <see cref="InlineBackends.OverriddenMembers"/>, the backend of the .NET
/// client's test of the same name: each member once, demanded where the server demands it.
/// </summary>
public sealed class OverriddenMemberRoundTripTests
{
    private static readonly Lazy<IReadOnlyList<EmittedFile>> Files = new(() => RecordedRequests.Generate(InlineBackend.Compile(InlineBackends.OverriddenMembers)));

    private const string Script = """
        import { createMembersClient } from "./rest-client";
        import { adapter } from "./recorder";

        async function main(): Promise<void> {
            const client = createMembersClient(adapter);
            await client.userTenancy({ tenant: 1, id: 2 });
            await client.teamTenancy({ tenant: 1, team: 3 });
            await client.period({ from: "2027-01-02" });
            await client.sized({});
            await client.measured({ size: 4 });
            await client.loose({ text: "t" });
            await client.looser({ more: 6 });
            await client.worded({ key: "k" });
            await client.renamed({ search: "s" });
            await client.orderSearch({ filter: { text: "a", customer: 3 } });
            await client.priceSearch({ filter: 1.5 });
            await client.fixedPaging({ page: 2 });
            await client.owned({ room: 2 });
            await client.deal({ price: "7 EUR" });
            await client.negotiable({});
            await client.queried({ trace: "a" });
            await client.line({ key: null });
            await client.ids({ value: [5, 6], page: 2 });
            await client.idsBody({ value: [5, 6], page: 2 });
            await client.reissued({ full_name: "a", rank: 2 });
            // @ts-expect-error The override inherits [BindRequired].
            await client.userTenancy({ id: 2 });
            // @ts-expect-error The override inherits [Required].
            await client.period({ to: "2027-01-02" });
            // @ts-expect-error [BindRequired] on the override.
            await client.measured({});
            // @ts-expect-error [BindRequired] on the override, of a member read from one text.
            await client.deal({});
            // @ts-expect-error The member that hides the base's is not bound.
            await client.fixedPaging({ size: 3, page: 2 });
            // @ts-expect-error [BindNever] on the override.
            await client.owned({ tenant: 1, room: 2 });
        }

        void main();
        """;

    [TypeScriptFact]
    public async Task What_Is_Sent_Arrives_And_What_The_Server_Demands_Is_Required()
    {
        var requests = RecordedRequests.Record(Files.Value, Script);
        await using var backend = await InlineBackend.HostAsync(InlineBackends.OverriddenMembers);

        var answers = new List<string>();
        foreach (var request in requests)
            answers.Add(await backend.SendAsync(request.Method, request.Url, request.Body));

        Assert.Equal(
            [
                """200 {"tenant":1,"secret":null,"id":2,"note":null}""",
                """200 {"tenant":1,"team":3,"secret":null,"id":null,"note":null}""",
                """200 {"from":"2027-01-02","to":null}""",
                """200 {"size":null}""",
                """200 {"size":4}""",
                """200 {"key":null,"text":"t"}""",
                """200 {"more":6,"key":null,"text":null}""",
                """200 {"key":"k","text":null}""",
                """200 {"search":"s"}""",
                """200 {"filter":{"customer":3,"text":"a"},"size":null}""",
                """200 {"filter":1.5,"size":null}""",
                """200 {"size":50,"page":2}""",
                """200 {"tenant":null,"room":2}""",
                """200 {"price":{"amount":7,"currency":"EUR"}}""",
                """200 {"price":null}""",
                """200 {"trace":"a"}""",
                """200 {"key":null}""",
                """200 {"value":[5,6],"page":2}""",
                """200 {"value":[5,6],"page":2}""",
                """200 {"extra":null,"full_name":"a","name":"base","rank":2}""",
                "400",
                "400",
                "400",
                "400",
                """200 {"size":50,"page":2}""",
                """200 {"tenant":null,"room":2}""",
            ],
            answers);
    }

    [Theory]
    [InlineData("userForm(form: { tenant: number; note?: string | null | undefined; id?: number | null | undefined }")]
    [InlineData("periodForm(form: { from: string; to?: string | null | undefined }")]
    [InlineData("measuredForm(form: { size: number }")]
    [InlineData("looseForm(form: { key?: number | null | undefined; text?: string | null | undefined }")]
    [InlineData("wordedForm(form: { key?: string | null | undefined; text?: string | null | undefined }")]
    // The binder asks the parameter of the record's constructor, which demands nothing.
    [InlineData("lineForm(form: { key?: number | null | undefined }")]
    public void A_Form_Has_The_Member_Once(string signature)
        => Assert.Contains(signature, Files.Value.Single(f => f.RelativePath == "rest-client.ts").Contents, StringComparison.Ordinal);
}
