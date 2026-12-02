using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #172: where <c>[ApiController]</c> reads a parameter from that names no source. The first
/// tests pin what ASP.NET Core does, with and without <c>[ApiController]</c> and with explicit
/// attributes; the others hold the generated .NET client to it for
/// <see cref="InlineBackends.InferredBinding"/>.
/// </summary>
public sealed class InferredBindingSourceRoundTripTests
{
    /// <summary>The same actions on a controller with and one without <c>[ApiController]</c>.</summary>
    private static string Facts(string controllerAttributes) => $$"""
        using Microsoft.AspNetCore.Mvc;

        namespace Backend;

        {{InlineBackends.BindingTypes}}
        [{{controllerAttributes}}Route("api")]
        public class ThingsController : ControllerBase
        {
            [HttpPut("blobs/{data}")] public string[] Put(byte[] data) => [$"Put {data?.Length.ToString() ?? "nothing"}"];
            [HttpPost("named/{item}")] public string[] Named(Item item) => [$"Named {item?.Id}"];
            [HttpPost("id/{id}")] public string[] NamedId(Item id) => [$"NamedId {id?.Id}"];
            [HttpPost("routed/{id}")] public string[] Routed([FromRoute] Item item) => [$"Routed {item?.Id}"];
            [HttpPost("queried/{item}")] public string[] Queried([FromQuery] Item item) => [$"Queried {item?.Id}"];
            [HttpGet("search")] public string[] Search(Item item) => [$"Search {item?.Id}"];
            [HttpGet("many")] public string[] Many(int[] ids) => [$"Many {string.Join("+", ids ?? [])}"];
            [HttpDelete("gone")] public string[] Gone(Item item) => [$"Gone {item?.Id}"];
            [HttpPost("save/{id}")] public string[] Save(int id, Item item) => [$"Save {id} {item?.Id}"];
            [HttpPost("opt")] public string[] Optional(Item? item = null) => [$"Optional {item?.Id.ToString() ?? "nothing"}"];
            [HttpPost("list")] public string[] List(List<string> names) => [$"List {string.Join("+", names ?? [])}"];
            [HttpPost("any")] public string[] Any(object anything) => [$"Any {anything}"];
            [HttpGet("kind/{kind}")] public string[] ByKind(Kind kind) => [$"ByKind {kind}"];
            [HttpPost("kind")] public string[] PostKind(Kind kind) => [$"PostKind {kind}"];
            [HttpPost("simple")] public string[] Simple(Guid? g, Version v, DateOnly d, Uri u) => [$"Simple {g} {v} {d:O} {u}"];
        {{InlineBackends.TextActions}}
        }
        """;

    [Theory]
    // A complex type is read from the body, also when its name is in the route. A request
    // without a body is refused with 415, and a value in the route or the query is not read.
    [InlineData("PUT", "/api/blobs/xyz", "\"AQID\"", "200 [\"Put 3\"]")]
    [InlineData("PUT", "/api/blobs/xyz", null, "415")]
    [InlineData("POST", "/api/named/5", """{"id":7}""", "200 [\"Named 7\"]")]
    [InlineData("POST", "/api/named/5?id=3", null, "415")]
    [InlineData("POST", "/api/id/5", """{"id":7}""", "200 [\"NamedId 7\"]")]
    // The placeholder still has to be there, with any text.
    [InlineData("PUT", "/api/blobs/{data}", "\"AQID\"", "200 [\"Put 3\"]")]
    [InlineData("PUT", "/api/blobs", "\"AQID\"", "404")]
    // Whatever the HTTP method.
    [InlineData("GET", "/api/search", """{"id":7}""", "200 [\"Search 7\"]")]
    [InlineData("GET", "/api/search?id=3", null, "415")]
    [InlineData("GET", "/api/many", "[1,2]", "200 [\"Many 1+2\"]")]
    [InlineData("GET", "/api/many?ids=1&ids=2", null, "415")]
    [InlineData("DELETE", "/api/gone", """{"id":7}""", "200 [\"Gone 7\"]")]
    [InlineData("DELETE", "/api/gone?id=3", null, "415")]
    [InlineData("POST", "/api/save/4", """{"id":7}""", "200 [\"Save 4 7\"]")]
    [InlineData("POST", "/api/list", """["a","b"]""", "200 [\"List a+b\"]")]
    [InlineData("POST", "/api/list?names=a", null, "415")]
    [InlineData("POST", "/api/any", """{"x":1}""", """200 ["Any {\"x\":1}"]""")]
    // A parameter that may be null needs no body.
    [InlineData("POST", "/api/opt", null, "200 [\"Optional nothing\"]")]
    [InlineData("POST", "/api/opt", """{"id":7}""", "200 [\"Optional 7\"]")]
    // An attribute that names the source decides.
    [InlineData("POST", "/api/routed/5", """{"id":7}""", "200 [\"Routed 5\"]")]
    [InlineData("POST", "/api/queried/5?id=3", """{"id":7}""", "200 [\"Queried 3\"]")]
    // What the framework converts from a string is read from the route when its name is
    // there, else from the query, never from the body: an enum, the simple types of the base
    // class library …
    [InlineData("GET", "/api/kind/Two", null, "200 [\"ByKind Two\"]")]
    [InlineData("POST", "/api/kind?kind=Two", null, "200 [\"PostKind Two\"]")]
    [InlineData("POST", "/api/kind", "\"Two\"", "200 [\"PostKind One\"]")]
    [InlineData("POST", "/api/simple?g=6f9619ff-8b86-d011-b42d-00c04fc964ff&v=1.2&d=2024-01-02&u=http://x/", null,
        "200 [\"Simple 6f9619ff-8b86-d011-b42d-00c04fc964ff 1.2 2024-01-02 http://x/\"]")]
    // … and a type the backend's own code parses from one text: a TryParse method,
    // IParsable<T> that is implemented explicitly, a type converter.
    [InlineData("GET", "/api/tag/abc", null, "200 [\"ByTag abc\"]")]
    [InlineData("POST", "/api/tag?tag=abc", null, "200 [\"PostTag abc\"]")]
    [InlineData("GET", "/api/code/abc", null, "200 [\"ByCode abc\"]")]
    [InlineData("POST", "/api/code?code=abc", null, "200 [\"PostCode abc\"]")]
    [InlineData("GET", "/api/colour/red", null, "200 [\"ByColour red\"]")]
    [InlineData("POST", "/api/colour?colour=red", null, "200 [\"PostColour red\"]")]
    // A model binder of its own, on the parameter or on its type, is the source: it reads the
    // route and the query, and a body is not asked for.
    [InlineData("POST", "/api/label/abc", null, "200 [\"ByLabel ABC\"]")]
    [InlineData("POST", "/api/label?label=abc", null, "200 [\"PostLabel ABC\"]")]
    [InlineData("POST", "/api/marked?marked=abc", null, "200 [\"PostMarked ABC\"]")]
    public async Task ApiController_Reads_A_Complex_Type_From_The_Body(string method, string url, string? body, string answer)
    {
        await using var backend = await InlineBackend.HostAsync(Facts("ApiController, "));
        Assert.Equal(answer, await backend.SendAsync(method, url, body));
    }

    [Fact]
    public async Task ApiExplorer_Names_The_Source_Of_Each_Parameter()
    {
        await using var backend = await InlineBackend.HostAsync(Facts("ApiController, "));
        var sources = backend.Describe(InlineBackend.Sources);

        Assert.Contains(sources, s => s.StartsWith("PUT api/blobs/{data} ", StringComparison.Ordinal) && s.Contains("data:Body", StringComparison.Ordinal));
        Assert.Contains(sources, s => s.StartsWith("GET api/search ", StringComparison.Ordinal) && s.Contains("item:Body", StringComparison.Ordinal));
        Assert.Contains(sources, s => s.StartsWith("GET api/many ", StringComparison.Ordinal) && s.Contains("ids:Body", StringComparison.Ordinal));
        Assert.Contains(sources, s => s.StartsWith("POST api/save/{id} ", StringComparison.Ordinal) && s.Contains("id:Path item:Body", StringComparison.Ordinal));
        Assert.Contains(sources, s => s.StartsWith("GET api/tag/{tag} ", StringComparison.Ordinal) && s.Contains("tag:Path", StringComparison.Ordinal));
        Assert.Contains(sources, s => s.StartsWith("POST api/tag ", StringComparison.Ordinal) && s.Contains("tag:Query", StringComparison.Ordinal));
        Assert.Contains(sources, s => s.StartsWith("GET api/code/{code} ", StringComparison.Ordinal) && s.Contains("code:Path", StringComparison.Ordinal));
        Assert.Contains(sources, s => s.StartsWith("POST api/code ", StringComparison.Ordinal) && s.Contains("code:Query", StringComparison.Ordinal));
        Assert.Contains(sources, s => s.StartsWith("GET api/colour/{colour} ", StringComparison.Ordinal) && s.Contains("colour:Path", StringComparison.Ordinal));
        Assert.Contains(sources, s => s.StartsWith("POST api/colour ", StringComparison.Ordinal) && s.Contains("colour:Query", StringComparison.Ordinal));
        Assert.Contains(sources, s => s.StartsWith("POST api/label ", StringComparison.Ordinal) && s.Contains("label:Custom", StringComparison.Ordinal));
        Assert.Contains(sources, s => s.StartsWith("POST api/marked ", StringComparison.Ordinal) && s.Contains("marked:Custom", StringComparison.Ordinal));
    }

    [Theory]
    // Without [ApiController] nothing is read from the body unless an attribute says so: an
    // object is bound by its members from the route and the query, a byte[] not at all.
    [InlineData("PUT", "/api/blobs/xyz", "\"AQID\"", "200 [\"Put nothing\"]")]
    [InlineData("POST", "/api/named/5", """{"id":7}""", "200 [\"Named 0\"]")]
    [InlineData("POST", "/api/save/4", """{"id":7}""", "200 [\"Save 4 4\"]")]
    [InlineData("GET", "/api/search?id=3", null, "200 [\"Search 3\"]")]
    [InlineData("GET", "/api/many?ids=1&ids=2", null, "200 [\"Many 1+2\"]")]
    [InlineData("POST", "/api/list?names=a", """["x"]""", "200 [\"List a\"]")]
    [InlineData("GET", "/api/kind/Two", null, "200 [\"ByKind Two\"]")]
    [InlineData("GET", "/api/tag/abc", null, "200 [\"ByTag abc\"]")]
    public async Task Without_ApiController_Nothing_Is_Inferred_From_The_Body(string method, string url, string? body, string answer)
    {
        await using var backend = await InlineBackend.HostAsync(Facts(""));
        Assert.Equal(answer, await backend.SendAsync(method, url, body));
    }

    private static readonly Lazy<InlineDotNetClient> Client = new(() => InlineDotNetClient.Generate(InlineBackends.InferredBinding));

    [Fact]
    public void A_Complex_Parameter_Is_The_Body_Of_The_Method()
    {
        var client = Client.Value;

        // "body" is the body; a path or query parameter has the action parameter's name.
        Assert.Equal(["body"], client.Parameters("ThingsClient", "PutAsync"));
        Assert.Equal(["body"], client.Parameters("ThingsClient", "NamedAsync"));
        Assert.Equal(["body"], client.Parameters("ThingsClient", "SearchAsync"));
        Assert.Equal(["id", "body"], client.Parameters("ThingsClient", "SaveAsync"));
        Assert.Equal(["kind"], client.Parameters("ThingsClient", "ByKindAsync"));
        Assert.Equal(["kind"], client.Parameters("ThingsClient", "PostKindAsync"));
        // A model binder of its own: a parameter as before, never the body.
        Assert.Equal(["label"], client.Parameters("ThingsClient", "ByLabelAsync"));
        Assert.Equal(["label"], client.Parameters("ThingsClient", "PostLabelAsync"));
        Assert.Equal(["marked"], client.Parameters("ThingsClient", "PostMarkedAsync"));
        // In the query the binder reads a text under the parameter's name, so the client takes
        // that text (#290). It used to send the object's ToString(), which the binder could not read.
        Assert.Contains("PostLabelAsync(string label, ", client.RestClients, StringComparison.Ordinal);
        Assert.Contains("PostMarkedAsync(string marked, ", client.RestClients, StringComparison.Ordinal);
    }

    [Fact]
    public void A_Type_The_Backend_Parses_From_Text_Is_A_String()
    {
        var clients = Client.Value.RestClients;

        Assert.Contains("ByTagAsync(string tag, ", clients);
        Assert.Contains("PostTagAsync(string tag, ", clients);
        Assert.Contains("ByCodeAsync(string code, ", clients);
        Assert.Contains("PostColourAsync(string colour, ", clients);
    }

    [Fact]
    public void What_The_Client_Cannot_Do_Better_Is_Reported()
        => Assert.Equal(
            ["Things.Explicit: SW2013", "Things.Many: SW2013", "Things.Named: SW2012", "Things.Put: SW2012", "Things.Search: SW2013"],
            Client.Value.Diagnostics.Where(d => d.Code is "SW2012" or "SW2013").Select(d => $"{d.Subject}: {d.Code}").Order());

    [Fact]
    public async Task The_Client_Sends_A_Complex_Parameter_As_The_Body()
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.InferredBinding);
        var client = Client.Value;
        var item = client.Create("Item", 7);
        var two = Enum.Parse(item.GetType().Assembly.GetTypes().Single(t => t.Name == "Kind"), "Two");
        Task<string> Call(string method, params object?[] arguments) => client.CallAsync(backend, "ThingsClient", method, arguments);

        // The placeholder nothing fills is sent as written, which the route still matches.
        // A byte[] is Base64 in JSON, which is what the .NET client writes.
        Assert.Equal("PUT /api/blobs/%7Bdata%7D → Put 3 bytes", await Call("PutAsync", new byte[] { 1, 2, 3 }));
        Assert.Equal("POST /api/named/%7Bitem%7D → Named 7", await Call("NamedAsync", item));
        // A body on GET and DELETE: HttpClient sends it (on .NET; not on .NET Framework).
        Assert.Equal("GET /api/search → Search 7", await Call("SearchAsync", item));
        Assert.Equal("GET /api/many → Many 1+2", await Call("ManyAsync", new[] { 1, 2 }));
        Assert.Equal("GET /api/explicit → Explicit 7", await Call("ExplicitAsync", item));
        Assert.Equal("DELETE /api/gone → Gone 7", await Call("GoneAsync", item));
        Assert.Equal("POST /api/save/4 → Save 4 7", await Call("SaveAsync", 4, item));
        // An enum is no complex type: the route, else the query.
        Assert.Equal("GET /api/kind/Two → ByKind Two", await Call("ByKindAsync", two));
        Assert.Equal("POST /api/kind?kind=Two → PostKind Two", await Call("PostKindAsync", two));
        // Nor is a type the backend parses from one text: the caller passes the text.
        Assert.Equal("GET /api/tag/a%20b → ByTag a b", await Call("ByTagAsync", "a b"));
        Assert.Equal("POST /api/tag?tag=a%20b → PostTag a b", await Call("PostTagAsync", "a b"));
        Assert.Equal("GET /api/code/abc → ByCode abc", await Call("ByCodeAsync", "abc"));
        Assert.Equal("POST /api/code?code=abc → PostCode abc", await Call("PostCodeAsync", "abc"));
        Assert.Equal("GET /api/colour/red → ByColour red", await Call("ByColourAsync", "red"));
        Assert.Equal("POST /api/colour?colour=red → PostColour red", await Call("PostColourAsync", "red"));
    }
}
