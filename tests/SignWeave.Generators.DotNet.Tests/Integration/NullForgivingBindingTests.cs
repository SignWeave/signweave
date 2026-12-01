using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #274: what ASP.NET Core does with a member of a reference type whose key a request leaves out,
/// by its initializer, per binding source: a JSON body (System.Text.Json), a query object and a
/// form (model binding). Every cell of the rows for reference types in the table of
/// <c>docs/reference/request-and-response-shapes.md</c> is a line here, asked of a hosted backend
/// under <c>[ApiController]</c>.
/// </summary>
public sealed class NullForgivingBindingTests
{
    /// <summary>The member <c>X</c> of each type, as it is declared; <c>Y</c> is always sent.</summary>
    internal static readonly (string Name, string Declaration, string Show)[] Members =
    [
        ("TextNone", "public class TextNone { public string X { get; set; } public int Y { get; set; } }", "value.X"),
        ("TextDefault", "public class TextDefault { public string X { get; set; } = default!; public int Y { get; set; } }", "value.X"),
        ("TextNull", "public class TextNull { public string X { get; init; } = null!; public int Y { get; set; } }", "value.X"),
        ("TextEmpty", "public class TextEmpty { public string X { get; set; } = \"\"; public int Y { get; set; } }", "value.X"),
        ("TextStringEmpty", "public class TextStringEmpty { public string X { get; set; } = string.Empty; public int Y { get; set; } }", "value.X"),
        ("TextPositionalDefault", "public record TextPositionalDefault(string X = default!, int Y = 0);", "value.X"),
        ("ObjectNone", "public class ObjectNone { public Inner X { get; set; } public int Y { get; set; } }", "value.X?.A"),
        ("ObjectDefault", "public class ObjectDefault { public Inner X { get; set; } = default!; public int Y { get; set; } }", "value.X?.A"),
        ("ObjectNull", "public class ObjectNull { public Inner X { get; set; } = null!; public int Y { get; set; } }", "value.X?.A"),
        ("ObjectNew", "public class ObjectNew { public Inner X { get; set; } = new(); public int Y { get; set; } }", "value.X?.A"),
        ("ListNone", "public class ListNone { public List<int> X { get; set; } public int Y { get; set; } }", "value.X?.Count"),
        ("ListDefault", "public class ListDefault { public List<int> X { get; set; } = default!; public int Y { get; set; } }", "value.X?.Count"),
        ("ListNull", "public class ListNull { public List<int> X { get; set; } = null!; public int Y { get; set; } }", "value.X?.Count"),
        ("ListNew", "public class ListNew { public List<int> X { get; set; } = new(); public int Y { get; set; } }", "value.X?.Count"),
        ("ListEmpty", "public class ListEmpty { public List<int> X { get; set; } = []; public int Y { get; set; } }", "value.X?.Count"),
        ("Oblivious", "#nullable disable\npublic class Oblivious { public string X { get; set; } public int Y { get; set; } }\n#nullable restore", "value.X"),
        ("ObliviousObject", "#nullable disable\npublic class ObliviousObject { public Inner X { get; set; } public int Y { get; set; } }\n#nullable restore", "value.X?.A"),
        ("ObliviousList", "#nullable disable\npublic class ObliviousList { public List<int> X { get; set; } public int Y { get; set; } }\n#nullable restore", "value.X?.Count"),
    ];

    internal static string Backend()
    {
        var actions = string.Join("\n", Members.Select(m => Actions(m.Name, m.Show)));
        return $$"""
            using Microsoft.AspNetCore.Mvc;

            namespace Backend;

            public class Inner { public int A { get; set; } }
            {{string.Join("\n", Members.Select(m => m.Declaration))}}

            [ApiController, Route("api/missing")]
            public class MissingController : ControllerBase
            {
            {{actions}}
            }
            """;
    }

    /// <summary>One action per binding source that answers what the member <c>X</c> is, or <c>null</c>.</summary>
    internal static string Actions(string name, string show)
    {
        var answer = "[(" + show + ")?.ToString() ?? \"null\"]";
        return $"""
                [HttpPost("body/{name}")] public string[] Body{name}([FromBody] {name} value) => {answer};
                [HttpGet("query/{name}")] public string[] Query{name}([FromQuery] {name} value) => {answer};
                [HttpPost("form/{name}")] public string[] Form{name}([FromForm] {name} value) => {answer};
            """;
    }

    private static async Task<string> Answer(InlineBackend backend, string source, string member)
    {
        using var request = source switch
        {
            "body" => new HttpRequestMessage(HttpMethod.Post, $"/api/missing/body/{member}")
            {
                Content = new StringContent("""{"Y":1}""", System.Text.Encoding.UTF8, "application/json"),
            },
            "query" => new HttpRequestMessage(HttpMethod.Get, $"/api/missing/query/{member}?Y=1"),
            _ => new HttpRequestMessage(HttpMethod.Post, $"/api/missing/form/{member}")
            {
                Content = new MultipartFormDataContent { { new StringContent("1"), "Y" } },
            },
        };
        using var response = await backend.Http.SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();
        return response.IsSuccessStatusCode ? $"200 {body}" : $"{(int)response.StatusCode}";
    }

    [Fact]
    public async Task A_Missing_Key_Of_A_Reference_Per_Initializer_And_Binding_Source()
    {
        await using var backend = await InlineBackend.HostAsync(Backend());

        var lines = new List<string>();
        foreach (var (name, _, _) in Members)
            lines.Add($"{name}: body {await Answer(backend, "body", name)} | query {await Answer(backend, "query", name)} | form {await Answer(backend, "form", name)}");

        // [ApiController] validates a reference that may not be null as required: a member that is
        // null after binding is refused, whatever left it null, a missing initializer or one that
        // is the null-forgiving default. An initializer that gives a value keeps the member, as
        // does a positional parameter's default, which the server does not validate. Without
        // nullable annotations nothing is validated.
        var actual = string.Join("\n", lines);
        Assert.True(actual == """
            TextNone: body 400 | query 400 | form 400
            TextDefault: body 400 | query 400 | form 400
            TextNull: body 400 | query 400 | form 400
            TextEmpty: body 200 [""] | query 200 [""] | form 200 [""]
            TextStringEmpty: body 200 [""] | query 200 [""] | form 200 [""]
            TextPositionalDefault: body 200 ["null"] | query 200 ["null"] | form 200 ["null"]
            ObjectNone: body 400 | query 400 | form 400
            ObjectDefault: body 400 | query 400 | form 400
            ObjectNull: body 400 | query 400 | form 400
            ObjectNew: body 200 ["0"] | query 200 ["0"] | form 200 ["0"]
            ListNone: body 400 | query 400 | form 400
            ListDefault: body 400 | query 400 | form 400
            ListNull: body 400 | query 400 | form 400
            ListNew: body 200 ["0"] | query 200 ["0"] | form 200 ["0"]
            ListEmpty: body 200 ["0"] | query 200 ["0"] | form 200 ["0"]
            Oblivious: body 200 ["null"] | query 200 ["null"] | form 200 ["null"]
            ObliviousObject: body 200 ["null"] | query 200 ["null"] | form 200 ["null"]
            ObliviousList: body 200 ["null"] | query 200 ["null"] | form 200 ["null"]
            """, actual);
    }

    private const string Notes = """
        using Microsoft.AspNetCore.Mvc;

        namespace Backend;

        public class NoteFilter { public string Text { get; init; } = default!; public string Tag { get; init; } = ""; public int Y { get; set; } }

        [ApiController, Route("api/notes")]
        public class NotesController : ControllerBase
        {
            [HttpGet] public string[] Find([FromQuery] NoteFilter filter) => [$"{filter.Text} {filter.Tag}"];
        }
        """;

    [Fact]
    public async Task The_Client_Requires_A_Member_The_Server_Refuses_Without()
    {
        var client = InlineDotNetClient.Generate(Notes);
        await using var backend = await InlineBackend.HostAsync(Notes);

        // In .NET a text that may not be null has no default either way (ADR 0033, addendum
        // #223): the caller gives it, and the request carries it.
        Assert.Contains("public sealed record NoteFilter(string Text, string Tag, int Y);", client.Files.Single(f => f.RelativePath == "Contracts.cs").Contents);
        Assert.Equal("GET /api/notes?Text=a&Tag=b&Y=0 → a b", await client.CallAsync(backend, "NotesClient", "FindAsync", client.Create("NoteFilter", "a", "b", 0)));
    }
}
