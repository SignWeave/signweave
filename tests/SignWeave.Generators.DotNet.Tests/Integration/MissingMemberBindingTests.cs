using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #262: what ASP.NET Core does with a member whose key a request leaves out, per binding
/// source: a JSON body (System.Text.Json), a query object and a form (model binding). Every cell
/// of the table in <c>docs/reference/request-and-response-shapes.md</c> is a line here, asked of
/// a hosted backend under <c>[ApiController]</c> and a nullable context.
/// </summary>
public sealed class MissingMemberBindingTests
{
    /// <summary>The member <c>X</c> of each type, as it is declared; <c>Y</c> is always sent.</summary>
    private static readonly (string Name, string Declaration)[] Members =
    [
        ("Initializer", "public class Initializer { public int X { get; set; } = 5; public int Y { get; set; } }"),
        ("ExplicitDefault", "public record ExplicitDefault(int X = 5, int Y = 0);"),
        ("None", "public class None { public int X { get; set; } public int Y { get; set; } }"),
        ("PositionalNone", "public record PositionalNone(int X, int Y);"),
        ("RequiredModifier", "public class RequiredModifier { public required int X { get; set; } public int Y { get; set; } }"),
        ("DataRequired", "public class DataRequired { [System.ComponentModel.DataAnnotations.Required] public int X { get; set; } public int Y { get; set; } }"),
        ("BindRequiredMember", "public class BindRequiredMember { [Microsoft.AspNetCore.Mvc.ModelBinding.BindRequired] public int X { get; set; } public int Y { get; set; } }"),
        ("JsonRequiredMember", "public class JsonRequiredMember { [System.Text.Json.Serialization.JsonRequired] public int X { get; set; } public int Y { get; set; } }"),
        ("Text", "public class Text { public string X { get; set; } public int Y { get; set; } }"),
        ("TextInitializer", "public class TextInitializer { public string X { get; set; } = \"t\"; public int Y { get; set; } }"),
        ("NullableText", "public class NullableText { public string? X { get; set; } public int Y { get; set; } }"),
        ("PositionalText", "public record PositionalText(string X, int Y);"),
    ];

    private static string Backend()
    {
        var actions = string.Join("\n", Members.Select(m => $$"""
                [HttpPost("body/{{m.Name}}")] public string[] Body{{m.Name}}([FromBody] {{m.Name}} value) => [$"{value.X}"];
                [HttpGet("query/{{m.Name}}")] public string[] Query{{m.Name}}([FromQuery] {{m.Name}} value) => [$"{value.X}"];
                [HttpPost("form/{{m.Name}}")] public string[] Form{{m.Name}}([FromForm] {{m.Name}} value) => [$"{value.X}"];
            """));
        return $$"""
            using Microsoft.AspNetCore.Mvc;

            namespace Backend;

            {{string.Join("\n", Members.Select(m => m.Declaration))}}

            [ApiController, Route("api/missing")]
            public class MissingController : ControllerBase
            {
            {{actions}}
            }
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
    public async Task A_Missing_Key_Per_Binding_Source()
    {
        await using var backend = await InlineBackend.HostAsync(Backend());

        var lines = new List<string>();
        foreach (var (name, _) in Members)
            lines.Add($"{name}: body {await Answer(backend, "body", name)} | query {await Answer(backend, "query", name)} | form {await Answer(backend, "form", name)}");

        // A value type: model binding leaves it at its default unless [BindRequired] says
        // otherwise, [Required] and the required modifier included; the serializer refuses a
        // missing key only for the required modifier and [JsonRequired]. A text that may not be
        // null is refused everywhere ([ApiController] validates it as required).
        Assert.Equal(
            """
            Initializer: body 200 ["5"] | query 200 ["5"] | form 200 ["5"]
            ExplicitDefault: body 200 ["5"] | query 200 ["5"] | form 200 ["5"]
            None: body 200 ["0"] | query 200 ["0"] | form 200 ["0"]
            PositionalNone: body 200 ["0"] | query 200 ["0"] | form 200 ["0"]
            RequiredModifier: body 400 | query 200 ["0"] | form 200 ["0"]
            DataRequired: body 200 ["0"] | query 200 ["0"] | form 200 ["0"]
            BindRequiredMember: body 200 ["0"] | query 400 | form 400
            JsonRequiredMember: body 400 | query 200 ["0"] | form 200 ["0"]
            Text: body 400 | query 400 | form 400
            TextInitializer: body 200 ["t"] | query 200 ["t"] | form 200 ["t"]
            NullableText: body 200 [""] | query 200 [""] | form 200 [""]
            PositionalText: body 400 | query 400 | form 400
            """,
            string.Join("\n", lines));
    }

    private const string Shelves = """
        using Microsoft.AspNetCore.Mvc;

        namespace Backend;

        public class Search { public bool Descending { get; init; } public int Page { get; set; } }
        public class Sheet { public int Copies { get; set; } public bool Color { get; set; } }

        [ApiController, Route("api/shelves")]
        public class ShelvesController : ControllerBase
        {
            [HttpGet] public string[] Find([FromQuery] Search search) => [$"{search.Descending} {search.Page}"];
            [HttpPost] public string[] Print([FromForm] Sheet sheet) => [$"{sheet.Copies} {sheet.Color}"];
        }
        """;

    [Fact]
    public async Task The_Dotnet_Client_Calls_Such_Members_As_Before()
    {
        // #262 makes the members optional in the model. The .NET record has no constant to
        // default them to, so a caller still passes a value; a form field that may be left out
        // is nullable and left out when null.
        var client = InlineDotNetClient.Generate(Shelves);
        await using var backend = await InlineBackend.HostAsync(Shelves);

        Assert.Contains("public sealed record Search(bool Descending, int Page);", client.Files.Single(f => f.RelativePath == "Contracts.cs").Contents);
        Assert.Equal(
            "GET /api/shelves?Descending=False&Page=0 → False 0",
            await client.CallAsync(backend, "ShelvesClient", "FindAsync", client.Create("Search", false, 0)));
        Assert.Contains("public sealed record ShelvesPrintForm(int? Copies = null, bool? Color = null);", client.RestClients);
        Assert.EndsWith("→ 0 True", await client.CallAsync(backend, "ShelvesClient", "PrintAsync", client.Create("ShelvesPrintForm", null, true)));
        // A form without any field: ASP.NET Core refuses a multipart body without a part, and
        // reads an empty urlencoded one, so that is what is sent.
        Assert.EndsWith("→ 0 False", await client.CallAsync(backend, "ShelvesClient", "PrintAsync", client.Create("ShelvesPrintForm", null, null)));
    }
}
