using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #301 in the TypeScript family: a generic type with a nullable member of its type parameter,
/// and generic types that do not use their type parameter, or use it only in a map, in extension
/// data or as another type's argument. The backend is
/// <see cref="InlineBackends.GenericMembers"/>, the one the .NET client's test of the same name
/// hosts. The client has to type-check with <c>noUnusedLocals</c> and <c>noUnusedParameters</c>,
/// which the base options of the check turn on.
/// </summary>
public sealed class GenericMemberRoundTripTests
{
    private static readonly Lazy<IReadOnlyList<EmittedFile>> Files = new(() => RecordedRequests.Generate(InlineBackend.Compile(InlineBackends.GenericMembers)));

    private const string Script = """
        import { createBoxClient } from "./rest-client";
        import { adapter } from "./recorder";

        async function main(): Promise<void> {
            const client = createBoxClient(adapter);
            await client.number({ value: 5 });
            await client.number({});
            await client.text({ value: "t" });
            await client.text({});
            await client.mark({ label: "m" });
            await client.tag({ label: "g" });
            await client.seededNumber({ value: 0 });
            await client.text({ value: null });
        }

        void main();
        """;

    private static string Schema => Files.Value.Single(f => f.RelativePath == "schema.ts").Contents;

    [Fact]
    public void A_Type_Parameter_That_No_Member_Uses_Gets_A_Leading_Underscore_And_Only_That_One()
    {
        Assert.Contains("export interface Box<T> {\n    value: T | null;\n}\n", Schema, StringComparison.Ordinal);
        Assert.Contains("export interface BoxInput<T> {\n    value?: T | null;\n}\n", Schema, StringComparison.Ordinal);
        Assert.Contains("export interface Marker<_T> {\n    label: string;\n}\n", Schema, StringComparison.Ordinal);
        Assert.Contains("export interface MarkerInput<_T> {\n    label?: string;\n}\n", Schema, StringComparison.Ordinal);
        // T stands only in what the server writes: the request shape does not use it.
        Assert.Contains("export interface Tagged<T> {\n    label: string;\n    last: T | null;\n}\n", Schema, StringComparison.Ordinal);
        Assert.Contains("export interface TaggedInput<_T> {\n    label?: string;\n}\n", Schema, StringComparison.Ordinal);
        // T in a map's value counts; in a map's key, which is a string in TypeScript, it does not.
        Assert.Contains("export interface Valued<T> {\n    items: { [key: string]: T };\n}\n", Schema, StringComparison.Ordinal);
        Assert.Contains("export interface Keyed<_T> {\n    items: { [key: string]: string };\n}\n", Schema, StringComparison.Ordinal);
        // Extension data is read as unknown values, so T is not used there (TypeParameterNameTests
        // holds the case where it is). T as another type's argument is used.
        Assert.Contains("export interface Open<_T> {\n    label: string;\n    [key: string]: unknown;\n}\n", Schema, StringComparison.Ordinal);
        Assert.Contains("export interface Wrap<T> {\n    inner: Marker<T>;\n}\n", Schema, StringComparison.Ordinal);
        Assert.Contains("export interface WrapInput<T> {\n    inner?: MarkerInput<T>;\n}\n", Schema, StringComparison.Ordinal);
        // The name with an underscore is taken by the other type parameter: one more underscore.
        Assert.Contains("export interface Clash<__T, _T> {\n    value: _T | null;\n}\n", Schema, StringComparison.Ordinal);
    }

    [TypeScriptFact]
    public void The_Client_Type_Checks()
        => TypeScriptCheck.AssertTypeChecks(Files.Value.Select(f => (f.RelativePath, f.Contents)));

    [TypeScriptFact]
    public async Task What_Is_Sent_Arrives()
    {
        var requests = RecordedRequests.Record(Files.Value, Script);
        await using var backend = await InlineBackend.HostAsync(InlineBackends.GenericMembers);

        var answers = new List<string>();
        foreach (var request in requests)
            answers.Add($"{request.Method} {request.Url} {request.Body} → {await backend.SendAsync(request.Method, request.Url, request.Body)}");

        Assert.Equal(
            [
                """POST /api/box/number {"value":5} → 200 {"value":5}""",
                """POST /api/box/number {} → 200 {"value":0}""",
                """POST /api/box/text {"value":"t"} → 200 {"value":"t"}""",
                """POST /api/box/text {} → 200 {"value":null}""",
                """POST /api/box/marker {"label":"m"} → 200 {"label":"m"}""",
                """POST /api/box/tagged {"label":"g"} → 200 {"label":"g","last":0}""",
                """POST /api/box/seeded-number {"value":0} → 200 {"value":0}""",
                """POST /api/box/text {"value":null} → 200 {"value":null}""",
            ],
            answers);
    }
}
