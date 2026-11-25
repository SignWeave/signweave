using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #46: the façade against a hub with <c>[Authorize]</c> (<see cref="HubAuthorizationPremiseTests"/>):
/// its <c>AccessTokenProvider</c> reaches the hub, a connection without a token fails with the
/// negotiation's status, which a network error does not have, and a refused invocation throws a
/// <c>HubException</c> on a connection that stays open.
/// </summary>
public sealed class HubAuthorizationRoundTripTests
{
    private static readonly Lazy<InlineHubClient> Client = new(() => InlineHubClient.Generate(HubBackends.Authorized));

    [Fact]
    public void The_Doc_Comments_Say_What_Connecting_And_Invoking_Require()
    {
        var hubs = Client.Value.HubClients;

        Assert.Contains(
            "/// <summary>Connecting requires an authenticated user. Without a valid token (AccessTokenProvider) the server refuses the connection: StartAsync, or the first call, throws an HttpRequestException whose StatusCode is 401, or 403 for a user that fails a requirement.</summary>\npublic interface ISecureHubClient",
            hubs, StringComparison.Ordinal);
        Assert.Contains(
            "    /// <summary>Requires an authenticated user with the role \"admin\": the server refuses a call of a user that fails it with a HubException; the connection stays open.</summary>\n    global::System.Threading.Tasks.Task<string> AdminAsync(",
            hubs, StringComparison.Ordinal);
        Assert.Contains("\npublic interface IOpenHubClient", hubs, StringComparison.Ordinal);
    }

    [Fact(Timeout = 30_000)]
    public async Task Without_A_Token_The_First_Call_Fails_With_401()
    {
        await using var backend = await InlineBackend.HostAsync(HubBackends.Authorized, listen: true);
        await using var facade = Client.Value.Connect(backend);
        var secure = InlineHubClient.Hub(facade, "Secure");

        var error = await Assert.ThrowsAsync<HttpRequestException>(async () => await secure.WhoAsync());
        Assert.Equal(System.Net.HttpStatusCode.Unauthorized, error.StatusCode);
    }

    [Fact(Timeout = 30_000)]
    public async Task With_A_Token_A_Call_The_User_May_Not_Make_Throws_And_The_Connection_Stays()
    {
        await using var backend = await InlineBackend.HostAsync(HubBackends.Authorized, listen: true);
        await using var facade = Client.Value.Connect(backend, options =>
            options.AccessTokenProvider = (Func<CancellationToken, Task<string?>>)(_ => Task.FromResult<string?>("ann")));
        var secure = InlineHubClient.Hub(facade, "Secure");

        Assert.Equal("ann", await secure.WhoAsync());
        var refused = await Assert.ThrowsAsync<Microsoft.AspNetCore.SignalR.HubException>(async () => await secure.AdminAsync());
        Assert.Equal("Failed to invoke 'Admin' because user is unauthorized", refused.Message);
        Assert.Equal("Connected", $"{secure.State}");
        Assert.Equal("open", await secure.OpenAsync());
    }

    [Fact(Timeout = 30_000)]
    public async Task A_Network_Error_Has_No_Status()
    {
        await using var facade = Client.Value.Connect(new Uri("http://127.0.0.1:9/"));
        var secure = InlineHubClient.Hub(facade, "Secure");

        var error = await Assert.ThrowsAsync<HttpRequestException>(async () => await secure.WhoAsync());
        Assert.Null(error.StatusCode);
    }
}
