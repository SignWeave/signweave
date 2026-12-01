using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #204: <c>[Produces(typeof(T))]</c> and <c>[Produces&lt;T&gt;]</c> say what an untyped result
/// writes on success. The first tests ask a real ApiExplorer and a real pipeline what the
/// attribute means to the framework; the others read the same source with SignWeave.
/// </summary>
/// <remarks>
/// ApiExplorer takes the attribute's type as the 200 response of every action it is on, also
/// over a typed return. The wire does not follow: the attribute changes no status and no body.
/// So SignWeave applies the type only where the return type says nothing (ADR 0019).
/// </remarks>
public sealed class ProducesTypeTests
{
    private const string Backend = """
        using Microsoft.AspNetCore.Mvc;

        namespace Backend;

        public record Item(int Id);
        public record Other(string Name);

        [ApiController, Route("api/things")]
        public class ThingsController : ControllerBase
        {
            [HttpGet("typed"), Produces(typeof(Item))] public IActionResult Typed() => Ok(new Item(1));
            [HttpGet("generic"), Produces<Item>] public IActionResult Generic() => Ok(new Item(1));
            [HttpGet("content"), Produces("application/json")] public IActionResult Content() => Ok(new Item(1));
            [HttpGet("named"), Produces("application/json", Type = typeof(Item))] public IActionResult Named() => Ok(new Item(1));
            [HttpGet("both"), Produces(typeof(Item)), ProducesResponseType(404)] public IActionResult Both() => Ok(new Item(1));
            [HttpGet("replaced"), Produces(typeof(Other))] public ActionResult<Item> Replaced() => new Item(1);
            [HttpGet("text"), Produces("text/plain", Type = typeof(string))] public IActionResult Text() => Ok("plain");

            // Both attributes for 200, in either order.
            [HttpGet("first"), Produces(typeof(Item)), ProducesResponseType(typeof(Other), 200)] public IActionResult First() => Ok(new Other("x"));
            [HttpGet("second"), ProducesResponseType(typeof(Other), 200), Produces(typeof(Item))] public IActionResult Second() => Ok(new Other("x"));
        }

        [ApiController, Route("api/whole"), Produces(typeof(Other))]
        public class WholeController : ControllerBase
        {
            [HttpGet("inherited")] public IActionResult Inherited() => Ok(new Other("x"));
            [HttpGet("own"), Produces(typeof(Item))] public IActionResult Own() => Ok(new Item(1));

            // A return type that says what is written.
            [HttpGet("item")] public ActionResult<Item> Item() => new Item(1);
            [HttpPost("nothing")] public void Nothing() { }
            [HttpDelete("gone")] public NoContentResult Gone() => NoContent();
            [HttpGet("made")] public CreatedResult Made() => Created("/api/whole/item", new Other("made"));
        }
        """;

    private static string Responses(Microsoft.AspNetCore.Mvc.ApiExplorer.ApiDescription description)
        => string.Join(",", description.SupportedResponseTypes.OrderBy(r => r.StatusCode).Select(r => $"{r.StatusCode}:{r.Type?.Name}"));

    [Fact]
    public async Task ApiExplorer_Takes_The_Type_Of_Produces_As_The_200_Response_Of_Every_Action()
    {
        await using var backend = await InlineBackend.HostAsync(Backend);

        Assert.Equal(
            [
                "DELETE api/whole/gone 200:Other",
                "GET api/things/both 200:Item,404:ProblemDetails",
                "GET api/things/content",
                // Of [Produces] and [ProducesResponseType] for 200, the one written later wins.
                "GET api/things/first 200:Other",
                "GET api/things/generic 200:Item",
                "GET api/things/named 200:Item",
                "GET api/things/replaced 200:Other",
                "GET api/things/second 200:Item",
                "GET api/things/text 200:String",
                "GET api/things/typed 200:Item",
                "GET api/whole/inherited 200:Other",
                "GET api/whole/item 200:Other",
                "GET api/whole/made 200:Other",
                "GET api/whole/own 200:Item",
                "POST api/whole/nothing 200:Other",
            ],
            backend.Describe(Responses));
    }

    [Theory]
    // The wire follows the action, not the attribute.
    [InlineData("GET", "/api/things/replaced", "200 application/json {\"id\":1}")]
    [InlineData("GET", "/api/whole/item", "200 application/json {\"id\":1}")]
    [InlineData("POST", "/api/whole/nothing", "200  ")]
    [InlineData("DELETE", "/api/whole/gone", "204  ")]
    [InlineData("GET", "/api/whole/made", "201 application/json {\"name\":\"made\"}")]
    [InlineData("GET", "/api/things/text", "200 text/plain plain")]
    public async Task The_Server_Writes_What_The_Action_Returns_Whatever_Produces_Names(string method, string url, string answer)
    {
        await using var backend = await InlineBackend.HostAsync(Backend);

        using var response = await backend.Http.SendAsync(new HttpRequestMessage(new HttpMethod(method), url));

        Assert.Equal(answer, $"{(int)response.StatusCode} {response.Content.Headers.ContentType?.MediaType} {await response.Content.ReadAsStringAsync()}");
    }

    private static readonly Lazy<InlineDotNetClient> Client = new(() => InlineDotNetClient.Generate(Backend));

    [Fact]
    public void The_Type_Of_Produces_Is_The_Body_Of_An_Untyped_Result()
    {
        var client = Client.Value;

        Assert.Contains("Task<Item> TypedAsync(", client.RestClients);
        Assert.Contains("Task<Item> GenericAsync(", client.RestClients);
        Assert.Contains("Task<Item> NamedAsync(", client.RestClients);
        Assert.Contains("Task<Other> InheritedAsync(", client.RestClients);
        Assert.Contains("Task<Item> OwnAsync(", client.RestClients);
        Assert.Contains("Task<ThingsBothResult> BothAsync(", client.RestClients);
        Assert.Contains("public sealed record Ok(Item Value) : ThingsBothResult;", client.RestClients);
        // A result class that says its status keeps it: the type is the body of that status.
        Assert.Contains("Task<Other> MadeAsync(", client.RestClients);
    }

    [Fact]
    public void A_Return_Type_That_Says_What_Is_Written_Wins_Over_Produces()
    {
        var client = Client.Value;

        Assert.Contains("Task<Item> ReplacedAsync(", client.RestClients);
        Assert.Contains("Task<Item> ItemAsync(", client.RestClients);
        Assert.Contains("Task NothingAsync(", client.RestClients);
        Assert.Contains("Task GoneAsync(", client.RestClients);
    }

    [Fact]
    public void ProducesResponseType_Wins_Over_Produces_For_Its_Status()
    {
        // Whatever their order: ApiExplorer's answer depends on it, a client's must not.
        Assert.Contains("Task<Other> FirstAsync(", Client.Value.RestClients);
        Assert.Contains("Task<Other> SecondAsync(", Client.Value.RestClients);
    }

    [Fact]
    public void Produces_Without_A_Type_Or_For_A_Body_That_Is_No_Json_Declares_Nothing()
    {
        // Content types alone name no type; a text/plain body is not what a client parses.
        Assert.Equal(
            ["Things.Content", "Things.Text"],
            Client.Value.Diagnostics.Where(d => d.Code == "SW2006").Select(d => d.Subject).Order(StringComparer.Ordinal));
        Assert.Contains("Task<object?> TextAsync(", Client.Value.RestClients);
    }

    [Theory]
    [InlineData("WholeClient", "ItemAsync", "GET /api/whole/item → Item { Id = 0 }")]
    [InlineData("WholeClient", "NothingAsync", "POST /api/whole/nothing")]
    [InlineData("WholeClient", "GoneAsync", "DELETE /api/whole/gone")]
    public async Task The_Client_Reads_What_The_Server_Writes(string client, string method, string answer)
    {
        await using var backend = await InlineBackend.HostAsync(Backend);

        Assert.Equal(answer, await Client.Value.CallAsync(backend, client, method));
    }
}
