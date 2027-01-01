using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #302: a class derived from a collection (<c>Tags : List&lt;string&gt;</c>) as a query parameter
/// or a form field is a list of its elements in the client, sent as repeated keys. As a member of
/// a query object it is left out with <c>SW2007</c>: the client's type holds it as an object, as
/// it does a class derived from a dictionary (#290). One that model binding cannot create or fill
/// is left out too. Before, generating such a client failed. What the framework does is pinned by
/// <see cref="CollectionClassBindingTests"/>.
/// </summary>
public sealed class CollectionClassRoundTripTests
{
    private static readonly Lazy<InlineDotNetClient> Client = new(() => InlineDotNetClient.Generate(CollectionClassBindingTests.Backend));

    [Fact]
    public async Task A_Class_Derived_From_A_Collection_Is_Sent_As_Repeated_Keys()
    {
        await using var backend = await InlineBackend.HostAsync(CollectionClassBindingTests.Backend);
        var client = Client.Value;

        var actual = string.Join("\n",
            await client.CallAsync(backend, "SetsClient", "QueryTagsAsync", new List<string> { "a", "b" }),
            await client.CallAsync(backend, "SetsClient", "QueryIdsAsync", new HashSet<int> { 1, 2 }, new List<int> { 3 }),
            await client.CallAsync(backend, "SetsClient", "FindAsync", client.Create("Filter", 9)),
            await client.CallAsync(backend, "SetsClient", "PostTagsAsync", client.Create("SetsPostTagsForm", new List<string> { "a", "b" })),
            await client.CallAsync(backend, "SetsClient", "SaveAsync", client.Create("SetsSaveForm", new List<string> { "a" }, new HashSet<int> { 1, 2 }, 3)));

        Assert.Equal(
            """
            GET /api/sets/tags?tags=a&tags=b → [a b] 5
            GET /api/sets/ids?ids=1&ids=2&nums=3 → [1 2] [3]
            GET /api/sets/filter?Max=9 → null 9
            POST /api/sets/tags {tags=a&tags=b} → [a b] 5
            POST /api/sets/upload {tags=a&ids=1&ids=2&max=3} → [a] [1 2] 3
            """,
            actual);
    }

    [Fact]
    public void What_The_Client_Cannot_Send_Is_Left_Out_With_Its_Reason()
    {
        var client = Client.Value;

        // The query object's record has no member it does not send.
        Assert.Equal(["Max"], client.Type("Filter").GetConstructors().Single().GetParameters().Select(p => p.Name));
        string[] expected =
        [
            "'filter.Tags' is a class derived from a collection, which the client does not write as a repeated key",
            "'items' (Items?) is a collection of objects or of collections",
            "'numbers' (ReadOnlyNums?) is a class derived from a collection that model binding cannot create or fill",
            "'numbers' (Sized?) is a class derived from a collection that model binding cannot create or fill",
        ];
        foreach (var start in expected)
            Assert.Contains(client.Diagnostics, d => d.Code == "SW2007" && d.Message.StartsWith(start, StringComparison.Ordinal));
    }
}
