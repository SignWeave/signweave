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

    [Theory(Timeout = 30_000)]
    // #255: an absolute URL is no path behind the base address; it was appended to it.
    [InlineData("{0}/rt/group")]
    [InlineData("ws://127.0.0.1:9/rt/group")]
    [InlineData("HTTPS://example.invalid/hub")]
    public async Task An_Absolute_Url_As_Path_Is_Refused_With_A_Pointer_To_Url(string path)
    {
        await using var backend = await InlineBackend.HostAsync(HubBackends.Routes, listen: true);
        await using var facade = Routes.Value.Connect(backend, options => HubOptions(options, "Literal").Path = string.Format(System.Globalization.CultureInfo.InvariantCulture, path, backend.BaseUrl));

        var refused = Record.Exception(() => InlineHubClient.Hub(facade, "Literal"))?.GetBaseException();

        var argument = Assert.IsType<ArgumentException>(refused);
        Assert.Equal("Path", argument.ParamName);
        Assert.StartsWith("LiteralHub.Path is a path behind BaseAddress, and '", argument.Message, StringComparison.Ordinal);
        Assert.Contains("is an absolute URL: set LiteralHub.Url for a hub at a URL of its own.", argument.Message, StringComparison.Ordinal);
    }

    [Theory]
    // The rule: a Path with "scheme://" is an absolute URL; one with "//" a URL without its
    // scheme; an empty one says nothing. Everything else is a path, a ':' in it as well.
    [InlineData("https://other/hub", "is an absolute URL: set LiteralHub.Url for a hub at a URL of its own.")]
    [InlineData("//other/hub", "names a host (a URL without its scheme): set LiteralHub.Url to the hub's whole URL.")]
    [InlineData("\\\\other\\hub", "names a host (a URL without its scheme): set LiteralHub.Url to the hub's whole URL.")]
    [InlineData("", "is empty: leave LiteralHub.Path null for the path read from the backend.")]
    [InlineData("  ", "is empty: leave LiteralHub.Path null for the path read from the backend.")]
    [InlineData("/hubs/a:b", null)]
    [InlineData("localhost:5311/hubs/x", null)]
    [InlineData("mailto:x", null)]
    public void What_Path_Takes(string path, string? refusal)
    {
        var options = Activator.CreateInstance(Routes.Value.Type("HubClientOptions"))!;
        options.GetType().GetProperty("Path")!.SetValue(options, path);
        var of = Routes.Value.Type("HubUrls").GetMethod("Of", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;

        var failure = Record.Exception(() => of.Invoke(null, [options, "Literal", new Uri("http://host/app/"), (Func<string>)(() => "/read")]))?.GetBaseException();

        if (refusal is null)
        {
            Assert.Null(failure);
            Assert.Equal("http://host/app/" + path.TrimStart('/'), (string)of.Invoke(null, [options, "Literal", new Uri("http://host/app/"), (Func<string>)(() => "/read")])!);
            return;
        }
        var argument = Assert.IsType<ArgumentException>(failure);
        Assert.Equal("Path", argument.ParamName);
        Assert.StartsWith($"LiteralHub.Path is a path behind BaseAddress, and '{path}' {refusal}", argument.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_Hub_Named_Like_A_Helper_Of_The_Facade_Compiles()
    {
        // #255: the helpers that build a hub's URL are no members of the class whose members the hubs are.
        const string Source = """
            using Microsoft.AspNetCore.Builder;
            using Microsoft.AspNetCore.SignalR;
            using Microsoft.Extensions.DependencyInjection;

            namespace Backend;

            public static class Startup
            {
                public static void Configure(IServiceCollection services) => services.AddSignalR();
                public static void Map(WebApplication app)
                {
                    app.MapHub<HasSchemeHub>("/hubs/a");
                    app.MapHub<HubUrlHub>("/hubs/b");
                    app.MapHub<OfHub>("/hubs/c");
                    app.MapHub<HubUrlsHub>("/hubs/d");
                }
            }

            public interface INone { }
            public class HasSchemeHub : Hub<INone> { public string Ping() => "a"; }
            public class HubUrlHub : Hub<INone> { public string Ping() => "b"; }
            public class OfHub : Hub<INone> { public string Ping() => "c"; }
            public class HubUrlsHub : Hub<INone> { public string Ping() => "d"; }
            """;

        var client = InlineHubClient.Generate(Source);

        Assert.NotNull(client.Type("HubUrls"));
    }

    [Theory(Timeout = 30_000)]
    // A relative Url is resolved as a browser resolves a link (RFC 3986): against the base
    // address's directory, which only a trailing slash makes the whole path; a leading slash
    // starts from the host. Path always goes behind the whole base address.
    [InlineData("/base/", "url", "hubs/based", "/base")]
    [InlineData("/base", "url", "hubs/based", "")]
    [InlineData("/base/", "url", "/hubs/based", "")]
    [InlineData("/base", "path", "hubs/based", "/base")]
    [InlineData("/base/", "path", "/hubs/based", "/base")]
    public async Task A_Relative_Url_Is_Resolved_Against_The_Base_Address_And_A_Path_Goes_Behind_It(string basePath, string option, string value, string answer)
    {
        await using var backend = await InlineBackend.HostAsync(HubBackends.PathBase, listen: true);
        await using var facade = PathBase.Value.Connect(backend, options =>
        {
            options.BaseAddress = new Uri(backend.BaseUrl + basePath);
            if (option == "url")
                HubOptions(options, "Based").Url = new Uri(value, UriKind.Relative);
            else
                HubOptions(options, "Based").Path = value;
        });

        Assert.Equal(answer, (string)await InlineHubClient.Hub(facade, "Based").PingAsync());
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
