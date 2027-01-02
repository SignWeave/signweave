using System.Text;
using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #337: the generated .NET client against <see cref="InlineBackends.OptionalBodies"/>. A body the
/// server does not need may be left out, and then the request has neither a body nor a content
/// type; a body that is given is sent as before, by the calls that were written before.
/// </summary>
public sealed class OptionalBodyRoundTripTests
{
    private static readonly Lazy<InlineDotNetClient> Client = new(() => InlineDotNetClient.Generate(InlineBackends.OptionalBodies));

    private static object Draft() => Client.Value.Create("LanternDraft", "Lina", 3);

    [Theory]
    [InlineData("PokeAsync(int id, LanternDraft? body = null, global::System.Threading.CancellationToken ct = default)")]
    [InlineData("NumberAsync(int? body = null, ")]
    [InlineData("SpottedAsync(Spot? body = null, ")]
    [InlineData("GlowingAsync(Glow? body = null, ")]
    [InlineData("TextAsync(string? body = null, ")]
    [InlineData("NumbersAsync(global::System.Collections.Generic.IList<int>? body = null, ")]
    [InlineData("AnyAsync(object? body = null, ")]
    [InlineData("FiveAsync(int? body = null, ")]
    [InlineData("AllowedNumberAsync(int? body = null, ")]
    // The server needs these.
    [InlineData("StrictAsync(LanternDraft body, ")]
    [InlineData("StrictNumberAsync(int body, ")]
    [InlineData("AllowedAsync(LanternDraft body, ")]
    [InlineData("RefusedAsync(LanternDraft body, ")]
    [InlineData("NeededAsync(LanternDraft body, ")]
    [InlineData("AsJsonAsync(LanternDraft body, ")]
    public void The_Body_Is_Optional_Where_The_Server_Does_Not_Need_It(string signature)
        => Assert.Contains(signature, Client.Value.RestClients, StringComparison.Ordinal);

    /// <summary>
    /// The body keeps its place among the other parameters. Behind the required header it would
    /// change places with it, which a call with two texts would not notice; so it stays before it
    /// and has no default there, which C# does not allow.
    /// </summary>
    [Fact]
    public void The_Body_Keeps_Its_Place_Among_The_Parameters()
    {
        Assert.Contains(
            "OrderAsync(int id, Filter filter, int count, LanternDraft? body, string key, string? part = null, int? page = null, string? trace = null, global::System.Threading.CancellationToken ct = default)",
            Client.Value.RestClients, StringComparison.Ordinal);
        Assert.Contains(
            "LaterAsync(int id, LanternDraft? body = null, string? part = null, int? page = null, string? trace = null, global::System.Threading.CancellationToken ct = default)",
            Client.Value.RestClients, StringComparison.Ordinal);
    }

    /// <summary>Calls written for the client that demanded every body, and new ones without it.</summary>
    [Fact]
    public void A_Call_That_Passes_A_Body_Compiles_As_Before()
        => Client.Value.CompileWith("""
            using System.Threading;
            using System.Threading.Tasks;
            using Backend.Client.Contracts;
            using Backend.Client.Rest;

            public static class Consumer
            {
                public static async Task Before(ILanternsClient lanterns, LanternDraft draft, CancellationToken ct)
                {
                    await lanterns.PokeAsync(1, draft);
                    await lanterns.PokeAsync(1, draft, ct);
                    await lanterns.NumberAsync(5, ct);
                    await lanterns.OrderAsync(1, new Filter(), 2, draft, "key", "part", 3, "trace", ct);
                    await lanterns.LaterAsync(1, draft, "part", 3, "trace", ct);
                }

                public static async Task Now(ILanternsClient lanterns, LanternDraft? maybe, CancellationToken ct)
                {
                    await lanterns.PokeAsync(1);
                    await lanterns.PokeAsync(1, maybe);
                    await lanterns.PokeAsync(1, ct: ct);
                    await lanterns.OrderAsync(1, new Filter(), 2, null, "key");
                    await lanterns.LaterAsync(1, part: "part");
                }
            }
            """);

    [Theory]
    [InlineData("LanternsClient", "ChangeAsync", "PUT /lanterns/1", "1")]
    [InlineData("LanternsClient", "MendAsync", "PATCH /lanterns/1", "1")]
    [InlineData("LanternsClient", "PokeAsync", "POST /lanterns/1/poke", "1")]
    [InlineData("LanternsClient", "DropAsync", "DELETE /lanterns/1", "1")]
    [InlineData("LanternsClient", "SearchAsync", "GET /lanterns/search", null)]
    [InlineData("LanternsClient", "ForgivenAsync", "POST /lanterns/forgiven", null)]
    [InlineData("LanternsClient", "JsonOnlyAsync", "POST /lanterns/json-only", null)]
    [InlineData("PlainClient", "PokeAsync", "POST /plain/poke", null)]
    [InlineData("OfDraftClient", "MaybeAsync", "POST /of-draft/maybe", null)]
    [InlineData("OldClient", "DefaultedAsync", "POST /old/defaulted", null)]
    public async Task With_And_Without_A_Body_On_Every_Method(string client, string method, string request, string? id)
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.OptionalBodies);
        object?[] Arguments(object? body) => id is null ? [body] : [int.Parse(id, System.Globalization.CultureInfo.InvariantCulture), body];
        var behind = id is null ? "" : " " + id;

        Assert.Equal($$"""{{request}} → {"Name":"Lina","Height":3} [application/json]{{behind}}""", await Client.Value.CallAsync(backend, client, method, Arguments(Draft())));
        Assert.Equal($"{request} → none [no type]{behind}", await Client.Value.CallAsync(backend, client, method, Arguments(null)));
    }

    [Fact]
    public async Task A_Value_Of_Every_Type_Arrives_And_None_Is_No_Body()
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.OptionalBodies);
        async Task<string> Call(string method, object? body) => (await Client.Value.CallAsync(backend, "LanternsClient", method, body)).Split(" → ")[1];

        // A value that looks like none is one: 0, false, "" and an empty list are sent.
        Assert.Equal("0 [application/json]", await Call("NumberAsync", 0));
        Assert.Equal("false [application/json]", await Call("SwitchAsync", false));
        Assert.Equal("\"\" [application/json]", await Call("TextAsync", ""));
        Assert.Equal("[] [application/json]", await Call("NumbersAsync", new List<int>()));
        Assert.Equal("""{"X":4} [application/json]""", await Call("SpottedAsync", Client.Value.Create("Spot", 4)));
        Assert.Equal("1 [application/json]", await Call("GlowingAsync", Client.Value.Value("Glow", "Bright")));
        Assert.Equal("7 [application/json]", await Call("FiveAsync", 7));

        foreach (var method in new[] { "NumberAsync", "SwitchAsync", "TextAsync", "NumbersAsync", "SpottedAsync", "GlowingAsync", "AnyAsync" })
            Assert.Equal("none [no type]", await Call(method, null));
        // The action's own default.
        Assert.Equal("5 [no type]", await Call("FiveAsync", null));
        Assert.Equal("0 [no type]", await Call("AllowedNumberAsync", null));
    }

    [Fact]
    public async Task Next_To_Parameters_Of_Every_Kind()
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.OptionalBodies);
        var filter = Client.Value.Create("Filter", 9);
        Task<string> Order(object? body) => Client.Value.CallAsync(backend, "LanternsClient", "OrderAsync", 1, filter, 2, body, "k", "p", 3, "t");
        Task<string> Later(object? body) => Client.Value.CallAsync(backend, "LanternsClient", "LaterAsync", 1, body, "p", 3, "t");

        const string Ordered = "POST /lanterns/1/order/p?Shade=9&count=2&page=3 [X-Key: k] [X-Trace: t] → ";
        Assert.Equal(Ordered + """{"Name":"Lina","Height":3} [application/json] 1 9 2 k p 3 t""", await Order(Draft()));
        Assert.Equal(Ordered + "none [no type] 1 9 2 k p 3 t", await Order(null));

        Assert.Equal("""POST /lanterns/1/later/p?page=3 [X-Trace: t] → {"Name":"Lina","Height":3} [application/json] 1 p 3 t""", await Later(Draft()));
        Assert.Equal("POST /lanterns/1/later/p?page=3 [X-Trace: t] → none [no type] 1 p 3 t", await Later(null));
    }

    /// <summary>
    /// The request itself: no content for a body that is left out, and the very bytes of a
    /// required body of the same type for one that is given. The content can be read more than
    /// once, as a handler that sends a request again needs it.
    /// </summary>
    [Theory]
    [InlineData("PokeAsync", "StrictAsync")]
    [InlineData("DropAsync", "StrictAsync")]
    public async Task The_Content_Of_The_Request(string optional, string required)
    {
        var requests = new List<(byte[]? Body, string? Type)>();
        using var http = new HttpClient(new Recorder(requests)) { BaseAddress = new Uri("http://localhost/") };

        await Client.Value.SendAsync(http, "LanternsClient", required, Draft());
        await Client.Value.SendAsync(http, "LanternsClient", optional, 1, Draft());
        await Client.Value.SendAsync(http, "LanternsClient", optional, 1, null);

        Assert.Equal("""{"Name":"Lina","Height":3}""", Encoding.UTF8.GetString(requests[0].Body!));
        Assert.Equal(requests[0].Body, requests[1].Body);
        Assert.Equal(("application/json", "application/json"), (requests[0].Type, requests[1].Type));
        Assert.Equal((null, null), requests[2]);
    }

    private sealed class Recorder(List<(byte[]?, string?)> requests) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Content is { } content)
            {
                var first = await content.ReadAsByteArrayAsync(cancellationToken);
                using var again = new MemoryStream();
                await content.CopyToAsync(again, cancellationToken);
                Assert.Equal(first, again.ToArray());
                requests.Add((first, content.Headers.ContentType?.ToString()));
            }
            else
            {
                requests.Add((null, null));
            }
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent("[]", Encoding.UTF8, "application/json") };
        }
    }
}
