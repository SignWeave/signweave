using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #58, ADR 0028: overloaded actions. The first tests pin which overloads of
/// <see cref="InlineBackends.Overloads"/> ASP.NET Core can route; the others hold the generated
/// .NET client to it: one method per overload that can be reached, none for the others.
/// </summary>
public sealed class OverloadedActionRoundTripTests : IAsyncLifetime
{
    private static readonly Lazy<InlineDotNetClient> Client = new(() => InlineDotNetClient.Generate(InlineBackends.Overloads));

    private InlineBackend _backend = null!;

    public async Task InitializeAsync() => _backend = await InlineBackend.HostAsync(InlineBackends.Overloads);

    public async Task DisposeAsync() => await _backend.DisposeAsync();

    [Theory]
    // Overloads with different templates are different endpoints.
    [InlineData("GET", "/api/items", null, "200 [\"Get()\"]")]
    [InlineData("GET", "/api/items/5", null, "200 [\"Get(5)\"]")]
    [InlineData("GET", "/api/items/newest?newest=true", null, "200 [\"Get(newest: True)\"]")]
    // So are overloads with one template and different HTTP methods.
    [InlineData("PUT", "/api/items/5", """{"id":1}""", "200 [\"Update(put 5, 1)\"]")]
    [InlineData("PATCH", "/api/items/5?dryRun=true", """{"id":1}""", "200 [\"Update(patch 5, 1, True)\"]")]
    // And overloads whose placeholders differ in a constraint.
    [InlineData("GET", "/api/search/find/5", null, "200 [\"Find(int 5)\"]")]
    [InlineData("GET", "/api/search/find/abc", null, "200 [\"Find(alpha abc)\"]")]
    // One template and one HTTP method: the framework cannot choose and throws, for every
    // request, whatever its query says.
    [InlineData("GET", "/api/items/same", null, "AmbiguousMatchException")]
    [InlineData("GET", "/api/items/same?x=1", null, "AmbiguousMatchException")]
    // Templates that differ in case and in the name of a placeholder match the same paths.
    [InlineData("GET", "/api/items/by/5", null, "AmbiguousMatchException")]
    [InlineData("GET", "/api/items/BY/abc", null, "AmbiguousMatchException")]
    // [Consumes] tells actions apart by the content type: a JSON request reaches the action
    // that consumes JSON, or the one without [Consumes] where no other names JSON.
    [InlineData("POST", "/api/items/typed", """{"id":1}""", "200 [\"Typed(json 1)\"]")]
    [InlineData("POST", "/api/items/mixed", """{"id":1}""", "200 [\"Mixed(any 1)\"]")]
    [InlineData("GET", "/api/search/load", null, "200 [\"LoadAsync()\"]")]
    [InlineData("GET", "/api/search/load/5", null, "200 [\"LoadAsync(5)\"]")]
    public async Task The_Framework_Routes_The_Overloads_It_Can_Tell_Apart(string method, string url, string? body, string answer)
        => Assert.Equal(answer, await _backend.SendAsync(method, url, body));

    [Fact]
    public void Every_Overload_That_Can_Be_Reached_Has_A_Method_Of_Its_Own()
    {
        // "Same" and "By" cannot be reached and have none.
        Assert.Equal(["GetAsync", "GetByIdAsync", "MixedAsync", "NewestAsync", "TypedAsync", "UpdatePatchAsync", "UpdatePutAsync"], Client.Value.Methods("ItemsClient"));
        Assert.Equal(["FindAsync", "FindByIdAsync"], Client.Value.Methods("OrdersClient"));
        Assert.Equal(["Find1Async", "Find2Async", "LoadAsync", "LoadByIdAsync", "QueryFastAsync", "QuerySlowAsync"], Client.Value.Methods("SearchClient"));
        Assert.Equal(["Hide2Async", "HideAsync"], Client.Value.Methods("PlainClient"));
    }

    [Fact]
    public void The_Overloads_The_Framework_Cannot_Tell_Apart_Are_Reported()
        => Assert.Equal(
            ["Items.By: SW2010", "Items.Mixed: SW2018", "Items.Same: SW2010", "Items.Typed: SW2018"],
            Client.Value.Diagnostics.Where(d => d.Code.StartsWith("SW2", StringComparison.Ordinal)).Select(d => $"{d.Subject}: {d.Code}").Order());

    [Fact]
    public void A_Multi_Status_Overload_Has_A_Result_Type_Of_Its_Own()
    {
        // Two records of one name did not compile (CS0101).
        Assert.Contains("public abstract record OrdersFindResult", Client.Value.RestClients);
        Assert.Contains("public abstract record OrdersFindByIdResult", Client.Value.RestClients);
    }

    [Fact]
    public async Task The_Client_Reaches_Each_Overload()
    {
        var item = Client.Value.Create("Item", 1);

        Assert.Equal("GET /api/items → Get()", await Call("ItemsClient", "GetAsync"));
        Assert.Equal("GET /api/items/5 → Get(5)", await Call("ItemsClient", "GetByIdAsync", 5));
        Assert.Equal("GET /api/items/newest?newest=True → Get(newest: True)", await Call("ItemsClient", "NewestAsync", true));
        Assert.Equal("PUT /api/items/5 → Update(put 5, 1)", await Call("ItemsClient", "UpdatePutAsync", 5, item));
        Assert.Equal("PATCH /api/items/5?dryRun=True → Update(patch 5, 1, True)", await Call("ItemsClient", "UpdatePatchAsync", 5, true, item));
        Assert.Equal("GET /api/search/fast?q=x → Query(fast x)", await Call("SearchClient", "QueryFastAsync", "x"));
        Assert.Equal("GET /api/search/slow?q=x → Query(slow x)", await Call("SearchClient", "QuerySlowAsync", "x"));
        Assert.Equal("GET /api/search/find/abc → Find(alpha abc)", await Call("SearchClient", "Find1Async", "abc"));
        Assert.Equal("GET /api/search/find/5 → Find(int 5)", await Call("SearchClient", "Find2Async", 5));
        // What distinguishes an overload stands before the suffix (#228).
        Assert.Equal("GET /api/search/load → LoadAsync()", await Call("SearchClient", "LoadAsync"));
        Assert.Equal("GET /api/search/load/5 → LoadAsync(5)", await Call("SearchClient", "LoadByIdAsync", 5));
        // Of the actions [Consumes] tells apart, the one that takes the JSON the client sends.
        Assert.Equal("POST /api/items/typed → Typed(json 1)", await Call("ItemsClient", "TypedAsync", item));
        Assert.Equal("POST /api/items/mixed → Mixed(any 1)", await Call("ItemsClient", "MixedAsync", item));
        Assert.Equal("GET /api/base/hide → Base.Hide", await Call("PlainClient", "HideAsync"));
        Assert.Equal("GET /api/base/hide2 → Plain.Hide", await Call("PlainClient", "Hide2Async"));
        Assert.Equal("GET /api/orders → OrdersFindResult.Ok Find()", await Call("OrdersClient", "FindAsync"));
        Assert.Equal("GET /api/orders/5 → OrdersFindByIdResult.Ok Find(5)", await Call("OrdersClient", "FindByIdAsync", 5));
    }

    private Task<string> Call(string client, string method, params object?[] arguments)
        => Client.Value.CallAsync(_backend, client, method, arguments);
}
