using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #79: a hub's URL in the façade's options, <c>&lt;Hub&gt;Hub.Path</c> and <c>&lt;Hub&gt;Hub.Url</c>,
/// against the hubs of <see cref="HubBackends.Routes"/> and <see cref="HubBackends.PathBase"/>,
/// whose paths <c>HubRouteRoundTripTests</c> pins.
/// </summary>
public sealed class HubUrlOptionRoundTripTests
{
    private static readonly Lazy<InlineHubClient> Routes = new(() => InlineHubClient.Generate(HubBackends.Routes));
    private static readonly Lazy<InlineHubClient> PathBase = new(() => InlineHubClient.Generate(HubBackends.PathBase));

    [Theory(Timeout = 30_000)]
    // The path the source does not say (SW3007), with and without its leading slash.
    [InlineData("ReadOnly", "/rt/readonly")]
    [InlineData("ReadOnly", "rt/readonly")]
    // A path that replaces the one that was read.
    [InlineData("Literal", "/rt/group")]
    public async Task Path_Replaces_The_Path_Behind_The_Base_Address(string hub, string path)
    {
        await using var backend = await InlineBackend.HostAsync(HubBackends.Routes, listen: true);
        await using var facade = Routes.Value.Connect(backend, options => HubOptions(options, hub).Path = path);

        var expected = hub == "Literal" ? "GroupHub" : hub + "Hub";
        Assert.Equal(expected, (string)await InlineHubClient.Hub(facade, hub).PingAsync());
    }

    [Fact(Timeout = 30_000)]
    public async Task Url_Wins_Over_The_Base_Address_And_The_Path()
    {
        await using var backend = await InlineBackend.HostAsync(HubBackends.Routes, listen: true);
        await using var facade = Routes.Value.Connect(backend, options =>
        {
            // REST elsewhere; the hub at an absolute URL of its own.
            options.BaseAddress = new Uri("http://127.0.0.1:9/");
            HubOptions(options, "Tenant").Path = "/ignored";
            HubOptions(options, "Tenant").Url = new Uri(backend.BaseUrl + "/rt/acme/hub");
        });

        Assert.Equal("TenantHub", (string)await InlineHubClient.Hub(facade, "Tenant").PingAsync());
    }

    [Fact(Timeout = 30_000)]
    public async Task A_Base_Address_With_A_Path_Keeps_It_In_Front_Of_The_Hub()
    {
        await using var backend = await InlineBackend.HostAsync(HubBackends.PathBase, listen: true);
        await using var facade = PathBase.Value.Connect(backend, options => options.BaseAddress = new Uri(backend.BaseUrl + "/base/"));

        // The detected /hubs/based behind the base address's /base.
        Assert.Equal("/base", (string)await InlineHubClient.Hub(facade, "Based").PingAsync());
    }

    [Fact]
    public void Without_A_Path_Or_Url_A_Hub_Whose_Path_Was_Not_Read_Says_Which_Option_To_Set()
    {
        var facade = Routes.Value.Facade;

        Assert.Contains("set ReadOnlyHub.Path or ReadOnlyHub.Url", facade, StringComparison.Ordinal);
    }

    private static dynamic HubOptions(dynamic options, string hub)
        => ((object)options).GetType().GetProperty(hub + "Hub")!.GetValue(options)!;
}
