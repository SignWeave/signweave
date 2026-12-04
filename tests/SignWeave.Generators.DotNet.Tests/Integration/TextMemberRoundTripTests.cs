using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #315: the members of a query object or a form object whose type parses itself, which the
/// client sends as their text. A member that earlier versions did not send is an init property
/// of the record, so every call that compiled before still compiles and sends what it sent. Only
/// a member the server demands is a parameter: the server refused every call without it.
/// What the framework does is pinned by <see cref="NestedMemberBindingTests"/>.
/// </summary>
public sealed class TextMemberRoundTripTests
{
    private const string Backend = InlineBackends.TextMembers;

    /// <summary>
    /// Calls written for the client that earlier versions generated (<c>Query(int Page, Label? L
    /// = null)</c>, <c>Positional(int Page, int Size = 10)</c>, <c>TextSaveForm(string? S = null,
    /// IList&lt;string&gt;? List = null, string? Note = null)</c>): by position, by name and as a
    /// deconstruction, each taking the body with <c>EnsureSuccess()</c> as the client has it since
    /// #297. Then calls that use what is new.
    /// </summary>
    private const string Consumer = """
        using System.Collections.Generic;
        using System.Net.Http;
        using System.Threading.Tasks;
        using Backend.Client;
        using Backend.Client.Contracts;
        using Backend.Client.Rest;

        namespace Consumer;

        public static class Calls
        {
            public static async Task<string> EarlierAsync(HttpClient http)
            {
                var client = new TextClient(http);
                var lines = new List<string>();
                var query = new Query(2);
                var (page, label) = query;
                var named = new Query(Page: 3, L: null);
                var positional = new Positional(1, 20);
                var (first, size) = positional;
                lines.Add(client.FindUrl(query).PathAndQuery + " → " + string.Join(",", await client.FindAsync(query).EnsureSuccess()) + $" ({page} {label ?? "null"})");
                lines.Add(client.FindUrl(named).PathAndQuery + " → " + string.Join(",", await client.FindAsync(named).EnsureSuccess()));
                lines.Add(client.FindPositionalUrl(positional).PathAndQuery + " → " + string.Join(",", await client.FindPositionalAsync(new Positional(1)).EnsureSuccess()) + $" ({first} {size})");
                lines.Add(string.Join(",", await client.SaveAsync(new TextSaveForm("1-2", new List<string> { "3-4" }, "n")).EnsureSuccess()));
                lines.Add(string.Join(",", await client.SaveAsync(new TextSaveForm(S: "1-2", Note: "n")).EnsureSuccess()));
                return string.Join("\n", lines);
            }

            public static async Task<string> NewAsync(HttpClient http)
            {
                var client = new TextClient(http);
                var lines = new List<string>();
                var query = new Query(2, "x") { S = "1-2", P = "3-4", In = new Inner { S = "5-6" }, List = ["7-8", "9-10"], Array = ["11-12"] };
                lines.Add(client.FindUrl(query).PathAndQuery + " → " + string.Join(",", await client.FindAsync(query).EnsureSuccess()));
                var maps = new Maps { Values = new Dictionary<string, string> { ["a"] = "1-2" }, Keys = new Dictionary<string, string> { ["3-4"] = "b" } };
                lines.Add(client.FindMapsUrl(maps).PathAndQuery + " → " + string.Join(",", await client.FindMapsAsync(maps).EnsureSuccess()));
                var demands = new Demands("1-2", "3-4", "5-6") { Free = "7-8" };
                lines.Add(client.FindDemandsUrl(demands).PathAndQuery + " → " + string.Join(",", await client.FindDemandsAsync(demands).EnsureSuccess()));
                var positional = new Positional(1) { S = "2-3" };
                lines.Add(client.FindPositionalUrl(positional).PathAndQuery + " → " + string.Join(",", await client.FindPositionalAsync(positional).EnsureSuccess()));
                lines.Add(string.Join(",", await client.SaveAsync(new TextSaveForm("1-2", ["3-4", "5-6"], "n", new Inner { S = "7-8" })).EnsureSuccess()));
                return string.Join("\n", lines);
            }
        }
        """;

    private static readonly Lazy<InlineDotNetClient> Client = new(() => InlineDotNetClient.Generate(Backend));

    private static async Task<string> RunAsync(InlineBackend backend, string method)
    {
        var calls = Client.Value.CompileWith(Consumer).GetType("Consumer.Calls")!;
        return await (Task<string>)calls.GetMethod(method)!.Invoke(null, [backend.Http])!;
    }

    [Fact]
    public async Task A_Call_Written_For_An_Earlier_Version_Compiles_And_Sends_What_It_Sent()
    {
        await using var backend = await InlineBackend.HostAsync(Backend);

        var actual = await RunAsync(backend, "EarlierAsync");

        Assert.Equal(
            """
            /api/text/query?Page=2 → 2 null 0~0 null null () () 0~0 (2 null)
            /api/text/query?Page=3 → 3 null 0~0 null null () () 0~0
            /api/text/positional?Page=1&Size=20 → 1 null 10 (1 20)
            1~2 (3~4) null n
            1~2 () null n
            """,
            actual);
    }

    [Fact]
    public async Task A_Type_That_Parses_Itself_Is_Sent_As_Its_Text_And_Arrives()
    {
        await using var backend = await InlineBackend.HostAsync(Backend);

        var actual = await RunAsync(backend, "NewAsync");

        // A list and an array repeat the key; a dictionary is sent as numbered pairs, its keys and
        // its values as text. A member without a setter is not sent: model binding does not set it.
        Assert.Equal(
            """
            /api/text/query?Page=2&S=1-2&P=3-4&L=x&In.S=5-6&List=7-8&List=9-10&Array=11-12 → 2 1~2 3~4 x 5~6 (7~8,9~10) (11~12) 0~0
            /api/text/maps?Values%5B0%5D.Key=a&Values%5B0%5D.Value=1-2&Keys%5B0%5D.Key=3-4&Keys%5B0%5D.Value=b → (a=1~2) (3~4=b)
            /api/text/demands?Bound=1-2&Marked=3-4&Plain=5-6&Free=7-8 → 1~2 3~4 5~6 7~8 null
            /api/text/positional?Page=1&S=2-3&Size=10 → 1 2~3 10
            1~2 (3~4,5~6) 7~8 n
            """,
            actual);
    }

    [Fact]
    public void A_New_Member_Is_An_Init_Property_And_A_Demanded_One_A_Parameter()
    {
        var client = Client.Value;

        string[] Parameters(string type) => client.Type(type).GetConstructors().Single().GetParameters().Select(p => p.Name!).ToArray();
        string[] InitProperties(string type)
            => client.Type(type).GetProperties().Where(p => p.SetMethod is not null && Parameters(type).All(n => n != p.Name)).Select(p => p.Name).ToArray();

        // The parameters are those earlier versions had, in their places. The member whose
        // converter only its base class declares keeps its place and is now a string.
        Assert.Equal(["Page", "L"], Parameters("Query"));
        Assert.Equal(typeof(string), client.Type("Query").GetProperty("L")!.PropertyType);
        Assert.Equal(["S", "P", "In", "List", "Array"], InitProperties("Query"));
        Assert.Equal(["Page", "Size"], Parameters("Positional"));
        Assert.Equal(["S"], InitProperties("Positional"));
        Assert.Equal(["S", "List", "Note", "In"], Parameters("TextSaveForm"));
        // The server refuses a request without these: [BindRequired], [Required], and a reference
        // that may not be null and has no initializer.
        Assert.Equal(["Bound", "Marked", "Plain", "Name"], Parameters("Demands"));
        Assert.Equal(["Free"], InitProperties("Demands"));
        Assert.Equal(["Values", "Keys"], InitProperties("Maps"));
        Assert.Equal(typeof(IReadOnlyDictionary<string, string>), client.Type("Maps").GetProperty("Keys")!.PropertyType);
    }

    [Fact]
    public void A_Record_That_Is_A_Json_Body_As_Well_Keeps_Its_Objects_And_Says_Why_The_Query_Leaves_Them_Out()
    {
        var client = Client.Value;

        // The warning gives no advice to change the backend: the server reads the text, and the
        // typescript family sends it.
        Assert.Equal(
            [
                "SW2007 Text.FindMixed: 'm.List' is or holds a type the backend parses from one text, which model binding reads. The dotnet client has one record for its type, which a JSON payload has as an object, so it cannot hold that text, and the member is left out of the request. The typescript, vue and react clients send that text.",
                "SW2007 Text.FindMixed: 'm.Map' is or holds a type the backend parses from one text, which model binding reads. The dotnet client has one record for its type, which a JSON payload has as an object, so it cannot hold that text, and the member is left out of the request. The typescript, vue and react clients send that text.",
                "SW2007 Text.FindMixed: 'm.S' is or holds a type the backend parses from one text, which model binding reads. The dotnet client has one record for its type, which a JSON payload has as an object, so it cannot hold that text, and the member is left out of the request. The typescript, vue and react clients send that text.",
            ],
            client.Diagnostics.Where(d => d.Code == "SW2007").Select(d => $"{d.Code} {d.Subject}: {d.Message}").Order(StringComparer.Ordinal));
    }
}
