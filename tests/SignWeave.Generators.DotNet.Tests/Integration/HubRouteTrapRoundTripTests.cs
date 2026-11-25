using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #64: the forms of <see cref="HubBackends.RouteTraps"/>, whose path a reading of the calls
/// alone gets wrong. A connection of the test's own shows where each hub is served; the façade
/// connects there, or has no URL and says why.
/// </summary>
public sealed class HubRouteTrapRoundTripTests
{
    private static readonly Lazy<InlineHubClient> Client = new(() => InlineHubClient.Generate(HubBackends.RouteTraps));

    [Theory(Timeout = 30_000)]
    [InlineData("api/helper", "HelperGroupHub")]
    [InlineData("api/v2/deep", "DeepHelperHub")]
    [InlineData("odd-group/odd", "OddHelperHub")]
    [InlineData("second/r", "ReassignedHub")]
    [InlineData("branch/b", "BranchHub")]
    // A hub mapped twice is served at both paths.
    [InlineData("twice/one", "TwiceHub")]
    [InlineData("twice/two", "TwiceHub")]
    [InlineData("live", "LiveHub")]
    public async Task The_Hub_Is_Served_Here(string path, string hub)
    {
        await using var backend = await InlineBackend.HostAsync(HubBackends.RouteTraps, listen: true);
        await using var connection = await InlineHubClient.ConnectAsync(backend, path);

        Assert.Equal(hub, await InlineHubClient.InvokeAsync<string>(connection, "Ping"));
    }

    [Theory(Timeout = 30_000)]
    [InlineData("helper")]
    [InlineData("first/r")]
    [InlineData("b")]
    [InlineData("old")]
    public async Task The_Hub_Is_Not_Served_Here(string path)
    {
        await using var backend = await InlineBackend.HostAsync(HubBackends.RouteTraps, listen: true);

        var refused = await Assert.ThrowsAnyAsync<Exception>(() => InlineHubClient.ConnectAsync(backend, path));
        Assert.Contains("404", refused.Message, StringComparison.Ordinal);
    }

    [Theory(Timeout = 30_000)]
    [InlineData("HelperGroup")]
    [InlineData("DeepHelper")]
    [InlineData("Branch")]
    [InlineData("Twice")]
    [InlineData("Live")]
    public async Task The_Facade_Connects_Where_The_Hub_Is_Served(string hub)
    {
        await using var backend = await InlineBackend.HostAsync(HubBackends.RouteTraps, listen: true);
        await using var facade = Client.Value.Connect(backend);

        Assert.Equal(hub + "Hub", (string)await InlineHubClient.Hub(facade, hub).PingAsync());
    }

    [Theory]
    [InlineData("OddHelper", "the prefix of the route group")]
    [InlineData("Reassigned", "is assigned more than once")]
    public void A_Path_That_Cannot_Be_Read_Soundly_Is_No_URL(string hub, string why)
    {
        var warning = Assert.Single(Client.Value.Diagnostics, d => d.Code == "SW3007" && d.Subject == hub + "Hub");
        Assert.Contains(why, warning.Message, StringComparison.Ordinal);
        Assert.Null(Client.Value.Model.Hubs.Single(h => h.Name == hub).RoutePath);
    }

    [Fact]
    public void A_Hub_Mapped_At_Two_Paths_Uses_The_First_And_Says_So()
    {
        Assert.Equal("/twice/one", Client.Value.Model.Hubs.Single(h => h.Name == "Twice").RoutePath);
        var warning = Assert.Single(Client.Value.Diagnostics, d => d.Code == "SW3009");
        Assert.Equal("TwiceHub", warning.Subject);
        Assert.Contains("'/twice/one', '/twice/two'", warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_Mapping_In_Code_That_Never_Runs_Does_Not_Count()
    {
        Assert.Equal("/live", Client.Value.Model.Hubs.Single(h => h.Name == "Live").RoutePath);
        Assert.DoesNotContain(Client.Value.Diagnostics, d => d.Subject == "LiveHub");
    }
}
