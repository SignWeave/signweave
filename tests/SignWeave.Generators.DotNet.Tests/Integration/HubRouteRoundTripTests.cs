using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #64: where <c>MapHub</c> maps a hub, in the forms of <see cref="HubBackends.Routes"/>. A
/// connection of the test's own shows where the hub is served; the generated façade has to
/// connect there, and say so where it cannot know.
/// </summary>
public sealed class HubRouteRoundTripTests
{
    private static readonly Lazy<InlineHubClient> Client = new(() => InlineHubClient.Generate(HubBackends.Routes));

    public static TheoryData<string, string> Served => new()
    {
        { "Literal", "rt/literal" },
        { "Options", "rt/options" },
        { "Const", "rt/const" },
        { "Slashless", "rt/slashless" },
        { "Group", "rt/group" },
        { "Nested", "api/v1/nested" },
        { "Helper", "rt/helper" },
        { "InGroup", "grp/inner" },
        { "ReadOnly", "rt/readonly" },
    };

    [Theory(Timeout = 30_000)]
    [MemberData(nameof(Served))]
    public async Task The_Hub_Is_Served_Where_MapHub_And_Its_Route_Groups_Put_It(string hub, string path)
    {
        await using var backend = await InlineBackend.HostAsync(HubBackends.Routes, listen: true);
        await using var connection = await InlineHubClient.ConnectAsync(backend, path);

        Assert.Equal(hub + "Hub", await InlineHubClient.InvokeAsync<string>(connection, "Ping"));
    }

    [Theory(Timeout = 30_000)]
    [InlineData("Literal")]
    [InlineData("Options")]
    [InlineData("Const")]
    [InlineData("Slashless")]
    [InlineData("Group")]
    [InlineData("Nested")]
    [InlineData("Helper")]
    [InlineData("InGroup")]
    public async Task The_Facade_Connects_Where_The_Hub_Is_Served(string hub)
    {
        await using var backend = await InlineBackend.HostAsync(HubBackends.Routes, listen: true);
        await using var facade = Client.Value.Connect(backend);

        Assert.Equal(hub + "Hub", (string)await InlineHubClient.Hub(facade, hub).PingAsync());
    }

    [Theory]
    [InlineData("ReadOnly", "the pattern Paths.ReadOnly is no constant")]
    [InlineData("Tenant", "has a route parameter")]
    public void A_Path_That_Cannot_Be_Read_Is_No_URL_And_A_Warning(string hub, string why)
    {
        var warning = Assert.Single(Client.Value.Diagnostics, d => d.Code == "SW3007" && d.Subject == hub + "Hub");
        Assert.Contains(why, warning.Message, StringComparison.Ordinal);
        Assert.Null(Client.Value.Model.Hubs.Single(h => h.Name == hub).RoutePath);
    }

    [Fact(Timeout = 30_000)]
    public async Task The_Facade_Refuses_To_Connect_A_Hub_Whose_Path_It_Does_Not_Know()
    {
        await using var backend = await InlineBackend.HostAsync(HubBackends.Routes, listen: true);
        await using var facade = Client.Value.Connect(backend);

        // client.Hubs.ReadOnly, through reflection.
        var thrown = Assert.Throws<System.Reflection.TargetInvocationException>(() => InlineHubClient.Hub(facade, "ReadOnly"));
        var refused = Assert.IsType<InvalidOperationException>(thrown.InnerException);
        Assert.Contains("SW3007", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_Hub_Without_A_MapHub_Call_Is_Assumed_At_The_Default_Path_With_A_Warning()
    {
        var warning = Assert.Single(Client.Value.Diagnostics, d => d.Code == "SW3008");
        Assert.Equal("UnmappedHub", warning.Subject);
        Assert.Contains("'/hubs/unmapped'", warning.Message, StringComparison.Ordinal);
        Assert.Equal("/hubs/unmapped", Client.Value.Model.Hubs.Single(h => h.Name == "Unmapped").RoutePath);
        Assert.Equal(["SW3007 ReadOnlyHub", "SW3007 TenantHub", "SW3008 UnmappedHub"],
            Client.Value.Diagnostics.Where(d => d.Code.StartsWith("SW3", StringComparison.Ordinal)).Select(d => $"{d.Code} {d.Subject}").Order(StringComparer.Ordinal));
    }

    [Fact(Timeout = 30_000)]
    public async Task UsePathBase_Serves_The_Hub_With_And_Without_The_Base()
    {
        await using var backend = await InlineBackend.HostAsync(HubBackends.PathBase, listen: true);
        await using var plain = await InlineHubClient.ConnectAsync(backend, "hubs/based");
        await using var based = await InlineHubClient.ConnectAsync(backend, "base/hubs/based");

        // The detected path, without the base, reaches the hub; so does the path behind the base.
        Assert.Equal("", await InlineHubClient.InvokeAsync<string>(plain, "Ping"));
        Assert.Equal("/base", await InlineHubClient.InvokeAsync<string>(based, "Ping"));
        Assert.Equal("/hubs/based", Assert.Single(InlineHubClient.Generate(HubBackends.PathBase).Model.Hubs).RoutePath);
    }
}
