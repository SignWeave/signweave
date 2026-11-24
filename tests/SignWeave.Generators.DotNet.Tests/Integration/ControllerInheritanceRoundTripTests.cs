using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #47: what a controller has from its base classes. The first test pins what ASP.NET Core
/// routes for <see cref="InlineBackends.Inheritance"/>; the others hold the generated .NET client
/// to it, against the same hosted backend.
/// </summary>
public sealed class ControllerInheritanceRoundTripTests : IAsyncLifetime
{
    private static readonly Lazy<InlineDotNetClient> Client = new(() => InlineDotNetClient.Generate(InlineBackends.Inheritance));

    private InlineBackend _backend = null!;

    public async Task InitializeAsync() => _backend = await InlineBackend.HostAsync(InlineBackends.Inheritance);

    public async Task DisposeAsync() => await _backend.DisposeAsync();

    [Theory]
    // An action of the base class is one of the derived controller, under the base's [Route].
    [InlineData("/api/base/ping", "200 [\"PlainController.Ping\"]")]
    // An override without a route attribute keeps the route of the method it overrides.
    [InlineData("/api/base/virt", "200 [\"Plain.Virt\"]")]
    [InlineData("/api/base/abs", "200 [\"Plain.Abs\"]")]
    // An override with a route attribute replaces it.
    [InlineData("/api/base/re", "404")]
    [InlineData("/api/base/re2", "200 [\"Plain.Re\"]")]
    // [NonAction] is inherited by an override; generic and static methods are no actions.
    [InlineData("/api/base/helper", "404")]
    [InlineData("/api/base/non", "404")]
    [InlineData("/api/base/gen", "404")]
    [InlineData("/api/base/stat", "404")]
    // A [Route] on the derived class replaces the one of the base class.
    [InlineData("/api/own/ping", "200 [\"OwnController.Ping\"]")]
    [InlineData("/api/own/virt", "200 [\"Base.Virt\"]")]
    [InlineData("/api/base/own/ping", "404")]
    // Two [Route]s on one class: the actions are served under both.
    [InlineData("/api/two/ping", "200 [\"TwoController.Ping\"]")]
    [InlineData("/api/deux/ping", "200 [\"TwoController.Ping\"]")]
    // The nearest class with a [Route] decides, also when it is abstract.
    [InlineData("/api/mid/ping", "200 [\"LeafController.Ping\"]")]
    [InlineData("/api/mid/abs", "200 [\"Leaf.Abs\"]")]
    // A generic base class: its actions with the type argument, and no controller of its own.
    [InlineData("/api/items/3", "200 [\"ItemsController.Get<Item> 3\"]")]
    [InlineData("/3", "404")]
    public async Task The_Framework_Routes_Inherited_Actions(string url, string answer)
        => Assert.Equal(answer, await _backend.GetAsync(url));

    [Fact]
    public async Task The_Framework_Binds_A_Generic_Base_Actions_Parameter_To_The_Type_Argument()
        => Assert.Equal("200 [\"ItemsController.Create Item { Id = 7 }\"]", await _backend.SendAsync("POST", "/api/items", """{"id":7}"""));

    [Fact]
    public async Task The_Framework_Leaves_A_Hidden_Action_An_Action()
    {
        await using var backend = await InlineBackend.HostAsync("""
            using Microsoft.AspNetCore.Mvc;

            namespace Backend;

            [ApiController, Route("api/base")]
            public abstract class BaseController : ControllerBase
            {
                [HttpGet("hide")] public string[] Hide() => ["Base.Hide"];
            }

            public class PlainController : BaseController
            {
                [HttpGet("hide2")] public new string[] Hide() => ["Plain.Hide"];
            }
            """);

        Assert.Equal("200 [\"Base.Hide\"]", await backend.GetAsync("/api/base/hide"));
        Assert.Equal("200 [\"Plain.Hide\"]", await backend.GetAsync("/api/base/hide2"));
    }

    [Fact]
    public void A_Client_Has_The_Actions_Of_Its_Controller_And_Of_The_Base_Classes()
    {
        Assert.Equal(["AbsAsync", "PingAsync", "ReAsync", "VirtAsync"], Client.Value.Methods("PlainClient"));
        Assert.Equal(["AbsAsync", "PingAsync", "ReAsync", "VirtAsync"], Client.Value.Methods("OwnClient"));
        Assert.Equal(["CreateAsync", "GetAsync"], Client.Value.Methods("ItemsClient"));
        // The generic class is no controller, so it has no client.
        Assert.DoesNotContain("CrudClient", Client.Value.RestClients);
    }

    [Theory]
    [InlineData("PlainClient", "PingAsync", "GET /api/base/ping → PlainController.Ping")]
    [InlineData("PlainClient", "VirtAsync", "GET /api/base/virt → Plain.Virt")]
    [InlineData("PlainClient", "AbsAsync", "GET /api/base/abs → Plain.Abs")]
    [InlineData("PlainClient", "ReAsync", "GET /api/base/re2 → Plain.Re")]
    [InlineData("OwnClient", "PingAsync", "GET /api/own/ping → OwnController.Ping")]
    [InlineData("OwnClient", "VirtAsync", "GET /api/own/virt → Base.Virt")]
    [InlineData("OwnClient", "AbsAsync", "GET /api/own/abs → Own.Abs")]
    [InlineData("TwoClient", "PingAsync", "GET /api/two/ping → TwoController.Ping")]
    [InlineData("LeafClient", "PingAsync", "GET /api/mid/ping → LeafController.Ping")]
    [InlineData("LeafClient", "AbsAsync", "GET /api/mid/abs → Leaf.Abs")]
    public async Task The_Client_Reaches_Every_Inherited_Action(string client, string method, string expected)
        => Assert.Equal(expected, await Client.Value.CallAsync(_backend, client, method));

    [Fact]
    public async Task The_Framework_Gives_An_Override_The_Attributes_Of_The_Action_It_Overrides()
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.InheritedAttributes);

        // Where a parameter is read from and under which name, and the declared responses
        // (ApiExplorer lists an annotated action's annotations only, ADR 0019).
        Assert.Equal(
            [
                "GET api/doc  → 404",
                "GET api/open  → 200",
                "GET api/secret  → 200",
                "POST api/named/{id} id:Path p:Query → 200",
                "POST api/q Page:Query → 200",
            ],
            backend.Describe(d => $"{InlineBackend.Sources(d)} → {InlineBackend.Statuses(d)}"));
        // [Authorize] and [AllowAnonymous] of the overridden action, next to the class's own.
        Assert.Equal(
            ["Plain.Doc: authorize", "Plain.Named: authorize", "Plain.Open: anonymous", "Plain.Query: authorize", "Plain.Secret: authorize"],
            backend.Authorization());
    }

    [Fact]
    public async Task The_Client_Sends_An_Overrides_Parameter_Where_The_Overridden_Action_Says()
    {
        var client = InlineDotNetClient.Generate(InlineBackends.InheritedAttributes);
        Assert.Equal(["filter"], client.Parameters("PlainClient", "QueryAsync"));
        Assert.Equal(["key", "page"], client.Parameters("PlainClient", "NamedAsync"));

        // Only the routes are called: the backend is hosted without authentication.
        var requests = new List<string>();
        using var http = new HttpClient(new Capture(requests)) { BaseAddress = new Uri("http://localhost/") };
        await client.SendAsync(http, "PlainClient", "QueryAsync", client.Create("Filter", 3));
        await client.SendAsync(http, "PlainClient", "NamedAsync", 5, 2);

        Assert.Equal(["POST /api/q?Page=3", "POST /api/named/5?p=2"], requests);
    }

    private sealed class Capture(List<string> requests) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            requests.Add($"{request.Method} {request.RequestUri!.PathAndQuery}");
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent("[]", System.Text.Encoding.UTF8, "application/json"),
            });
        }
    }

    [Fact]
    public async Task The_Client_Of_A_Generic_Base_Controller_Sends_The_Type_Argument()
    {
        Assert.Equal("GET /api/items/3 → ItemsController.Get<Item> 3", await Client.Value.CallAsync(_backend, "ItemsClient", "GetAsync", 3));
        Assert.Equal(
            "POST /api/items → ItemsController.Create Item { Id = 7 }",
            await Client.Value.CallAsync(_backend, "ItemsClient", "CreateAsync", Client.Value.Create("Item", 7)));
    }
}
