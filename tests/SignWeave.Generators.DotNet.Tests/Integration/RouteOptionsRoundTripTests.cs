using Microsoft.Extensions.DependencyInjection;
using SignWeave.Config;
using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #361, ADR 0001 (addendum): what the three switches of <c>RouteOptions</c> do. The first tests
/// pin the framework: the switches change the links it writes, never what it matches. The others
/// hold the generated client to the links, with <c>LowercaseUrls</c> read from the backend's
/// startup code.
/// </summary>
public sealed class RouteOptionsRoundTripTests
{
    public static TheoryData<string, string> Links => new()
    {
        { "none", "/Api/Signals/5/Beacons?filter=Red" },
        { "LowercaseUrls", "/api/signals/5/beacons?filter=Red" },
        { "LowercaseUrls LowercaseQueryStrings", "/api/signals/5/beacons?filter=red" },
        // LowercaseQueryStrings lower-cases the query also without LowercaseUrls, its values included.
        { "LowercaseQueryStrings", "/Api/Signals/5/Beacons?filter=red" },
        { "AppendTrailingSlash", "/Api/Signals/5/Beacons/?filter=Red" },
        { "LowercaseUrls AppendTrailingSlash", "/api/signals/5/beacons/?filter=Red" },
    };

    [Theory]
    [MemberData(nameof(Links))]
    public async Task The_Switches_Change_The_Links_The_Framework_Writes(string switches, string link)
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.RouteOptionLinks, Set(switches));

        Assert.Equal($"200 [\"{link}\"]", await backend.GetAsync("/Api/Signals/Links"));
    }

    [Theory]
    [MemberData(nameof(Links))]
    public async Task The_Switches_Change_Nothing_The_Framework_Matches(string switches, string link)
    {
        _ = link;
        await using var backend = await InlineBackend.HostAsync(InlineBackends.RouteOptionLinks, Set(switches));

        // Matched without regard to case, with or without a trailing slash, in every set-up.
        Assert.Equal("200 [\"Beacons 5 Red\"]", await backend.GetAsync("/Api/Signals/5/Beacons?filter=Red"));
        Assert.Equal("200 [\"Beacons 5 Red\"]", await backend.GetAsync("/api/signals/5/beacons?filter=Red"));
        Assert.Equal("200 [\"Beacons 5 Red\"]", await backend.GetAsync("/api/signals/5/beacons/?FILTER=Red"));
        // ApiExplorer, which OpenAPI documents are built from, follows LowercaseUrls alone, and
        // keeps the names of placeholders.
        Assert.Equal(
            switches.Contains("LowercaseUrls", StringComparison.Ordinal)
                ? ["GET api/signals/links", "GET api/signals/{Id}/beacons"]
                : ["GET Api/Signals/Links", "GET Api/Signals/{Id}/Beacons"],
            backend.Describe());
    }

    [Fact]
    public async Task PostConfigure_Runs_After_Every_Configure_Whatever_The_Order_Of_The_Calls()
    {
        // Why constants that contradict each other are not read (#361, review): the order of the
        // calls in the source does not say which one the host ends with.
        await using var backend = await InlineBackend.HostAsync(InlineBackends.RouteOptionLinks, services =>
        {
            services.PostConfigure<Microsoft.AspNetCore.Routing.RouteOptions>(o => o.LowercaseUrls = true);
            services.Configure<Microsoft.AspNetCore.Routing.RouteOptions>(o => o.LowercaseUrls = false);
        });

        Assert.Equal("200 [\"/api/signals/5/beacons?filter=Red\"]", await backend.GetAsync("/Api/Signals/Links"));
    }

    [Fact]
    public async Task A_Literal_LowercaseUrls_In_The_Startup_Code_Gives_The_Path_The_Framework_Writes()
    {
        var client = InlineDotNetClient.Generate(InlineBackends.LowercaseUrlsInStartup);
        await using var backend = await InlineBackend.HostAsync(InlineBackends.LowercaseUrlsInStartup);

        Assert.Equal("200 [\"/api/signals/5/beacons?filter=Red\"]", await backend.GetAsync("/api/signals/links"));
        Assert.Equal("GET /api/signals/5/beacons?filter=Red → Beacons 5 Red", await client.CallAsync(backend, "SignalsClient", "BeaconsAsync", 5, "Red"));
    }

    [Fact]
    public async Task The_Key_Wins_Over_What_Is_Read()
    {
        var client = InlineDotNetClient.Generate(
            InlineBackends.LowercaseUrlsInStartup, new SignWeaveConfig { RouteOptions = new Config.RouteOptions { LowercaseUrls = false } });
        await using var backend = await InlineBackend.HostAsync(InlineBackends.LowercaseUrlsInStartup);

        Assert.Equal("GET /Api/Signals/5/Beacons?filter=Red → Beacons 5 Red", await client.CallAsync(backend, "SignalsClient", "BeaconsAsync", 5, "Red"));
    }

    private static Action<IServiceCollection> Set(string switches) => services => services.Configure<Microsoft.AspNetCore.Routing.RouteOptions>(o =>
    {
        o.LowercaseUrls = switches.Contains("LowercaseUrls", StringComparison.Ordinal);
        o.LowercaseQueryStrings = switches.Contains("LowercaseQueryStrings", StringComparison.Ordinal);
        o.AppendTrailingSlash = switches.Contains("AppendTrailingSlash", StringComparison.Ordinal);
    });
}
