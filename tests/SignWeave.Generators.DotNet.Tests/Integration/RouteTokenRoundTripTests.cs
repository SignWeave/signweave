using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using SignWeave.Config;
using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #57, ADR 0001: the route tokens <c>[controller]</c>, <c>[action]</c> and <c>[area]</c>. The
/// first tests pin what ASP.NET Core replaces them with for <see cref="InlineBackends.RouteTokens"/>,
/// also with the options that change it; the others hold the generated .NET client to it.
/// </summary>
public sealed class RouteTokenRoundTripTests
{
    [Theory]
    // [action] is the method's name, without a trailing "Async".
    [InlineData("/api/Reports/Daily", "200 [\"Daily\"]")]
    [InlineData("/api/Reports/Weekly/5", "200 [\"Weekly 5\"]")]
    [InlineData("/api/Reports/Monthly", "200 [\"MonthlyAsync\"]")]
    [InlineData("/api/Reports/MonthlyAsync", "404")]
    // [ActionName] replaces it, and is taken as it is.
    [InlineData("/api/Reports/yearly", "200 [\"Annual\"]")]
    [InlineData("/api/Reports/Annual", "404")]
    [InlineData("/api/Reports/NamedAsync", "200 [\"Named\"]")]
    [InlineData("/api/Reports/Named", "404")]
    // Tokens in an absolute template of the action.
    [InlineData("/abs/Reports/Absolute", "200 [\"Absolute\"]")]
    // [area] is the [Area] of the controller, of a base class, or of the action, which wins.
    [InlineData("/admin/Users", "200 [\"List\"]")]
    [InlineData("/admin/Users/Details/7", "200 [\"Details 7\"]")]
    [InlineData("/other/Users/over", "200 [\"Over\"]")]
    [InlineData("/admin/Users/over", "404")]
    [InlineData("/base/Tags", "200 [\"All\"]")]
    // "[[" and "]]" are literal brackets, in a constraint too; a token's name has any case.
    [InlineData("/admin/Users/[x]/Lit", "200 [\"Lit\"]")]
    [InlineData("/base/Tags/re/abc", "200 [\"Re abc\"]")]
    [InlineData("/base/Tags/re/abd", "404")]
    // [controller] is the class name without "Controller", in any case.
    [InlineData("/api/lower", "200 [\"lower\"]")]
    [InlineData("/api/lowerCONTROLLER", "404")]
    // Routes are matched without regard to case.
    [InlineData("/api/reports/daily", "200 [\"Daily\"]")]
    public async Task The_Framework_Replaces_The_Tokens(string url, string answer)
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.RouteTokens);
        Assert.Equal(answer, await backend.GetAsync(url));

        // LowercaseUrls changes the links the framework writes, not what it matches.
        await using var lowercase = await InlineBackend.HostAsync(InlineBackends.RouteTokens, services => services.AddRouting(o => o.LowercaseUrls = true));
        Assert.Equal(answer, await lowercase.GetAsync(url));
    }

    [Fact]
    public async Task The_Framework_Keeps_The_Async_Suffix_When_The_Option_Is_Off()
    {
        await using var backend = await InlineBackend.HostAsync(
            InlineBackends.RouteTokens, services => services.Configure<MvcOptions>(o => o.SuppressAsyncSuffixInActionNames = false));

        Assert.Equal("200 [\"MonthlyAsync\"]", await backend.GetAsync("/api/Reports/MonthlyAsync"));
        Assert.Equal("404", await backend.GetAsync("/api/Reports/Monthly"));
        Assert.Equal("200 [\"Named\"]", await backend.GetAsync("/api/Reports/NamedAsync"));
    }

    [Fact]
    public async Task The_Framework_Refuses_To_Start_With_A_Token_Without_A_Value()
    {
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => InlineBackend.HostAsync("""
            using Microsoft.AspNetCore.Mvc;

            namespace Backend;

            [ApiController, Route("[area]/[controller]")]
            public class UsersController : ControllerBase
            {
                [HttpGet] public string[] List() => ["List"];
            }
            """));

        Assert.Contains("a replacement value for the token 'area' could not be found", refused.Message);
    }

    public static TheoryData<string, string, string, object?[]> Calls => new()
    {
        { "ReportsClient", "DailyAsync", "GET /api/Reports/Daily → Daily", [] },
        { "ReportsClient", "WeeklyAsync", "GET /api/Reports/Weekly/5 → Weekly 5", [5] },
        { "ReportsClient", "MonthlyAsync", "GET /api/Reports/Monthly → MonthlyAsync", [] },
        { "ReportsClient", "AnnualAsync", "GET /api/Reports/yearly → Annual", [] },
        { "ReportsClient", "NamedAsync", "GET /api/Reports/NamedAsync → Named", [] },
        { "ReportsClient", "AbsoluteAsync", "GET /abs/Reports/Absolute → Absolute", [] },
        { "UsersClient", "ListAsync", "GET /admin/Users → List", [] },
        { "UsersClient", "DetailsAsync", "GET /admin/Users/Details/7 → Details 7", [7] },
        { "UsersClient", "LitAsync", "GET /admin/Users/[x]/Lit → Lit", [] },
        { "UsersClient", "OverAsync", "GET /other/Users/over → Over", [] },
        { "TagsClient", "AllAsync", "GET /base/Tags → All", [] },
        { "TagsClient", "ReAsync", "GET /base/Tags/re/abc → Re abc", ["abc"] },
        { "lowerCONTROLLERClient", "AllAsync", "GET /api/lower → lower", [] },
    };

    [Theory]
    [MemberData(nameof(Calls))]
    public async Task The_Client_Requests_The_Path_The_Framework_Serves(string client, string method, string expected, object?[] arguments)
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.RouteTokens);
        Assert.Equal(expected, await Default.Value.CallAsync(backend, client, method, arguments));
    }

    [Fact]
    public async Task With_LowercaseUrls_The_Client_Writes_A_Tokens_Value_In_Lower_Case_And_Still_Reaches_The_Action()
    {
        var client = InlineDotNetClient.Generate(InlineBackends.RouteTokens, new SignWeaveConfig { RouteOptions = new RouteOptions { LowercaseUrls = true } });
        await using var backend = await InlineBackend.HostAsync(InlineBackends.RouteTokens, services => services.AddRouting(o => o.LowercaseUrls = true));

        Assert.Equal("GET /api/reports/weekly/5 → Weekly 5", await client.CallAsync(backend, "ReportsClient", "WeeklyAsync", 5));
        Assert.Equal("GET /admin/users/details/7 → Details 7", await client.CallAsync(backend, "UsersClient", "DetailsAsync", 7));
        Assert.Equal("GET /other/users/over → Over", await client.CallAsync(backend, "UsersClient", "OverAsync"));
    }

    [Fact]
    public async Task Without_The_Suffix_Option_The_Client_Keeps_The_Async_Suffix_Too()
    {
        var client = InlineDotNetClient.Generate(
            InlineBackends.RouteTokens, new SignWeaveConfig { RouteOptions = new RouteOptions { SuppressAsyncSuffixInActionNames = false } });
        await using var backend = await InlineBackend.HostAsync(
            InlineBackends.RouteTokens, services => services.Configure<MvcOptions>(o => o.SuppressAsyncSuffixInActionNames = false));

        Assert.Equal("GET /api/Reports/MonthlyAsync → MonthlyAsync", await client.CallAsync(backend, "ReportsClient", "MonthlyAsync"));
    }

    private const string Platform = """
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.Extensions.DependencyInjection;

        namespace Platform;

        public static class Setup
        {
            public static void AddPlatform(IServiceCollection services) => services.Configure<MvcOptions>(Keep);

            private static void Keep(MvcOptions options) => options.SuppressAsyncSuffixInActionNames = false;
        }
        """;

    [Theory]
    // #380: what the startup code sets is what the client writes, without a key.
    [InlineData("", "/api/Reports/Monthly")]
    [InlineData("services.Configure<MvcOptions>(o => o.SuppressAsyncSuffixInActionNames = false);", "/api/Reports/MonthlyAsync")]
    [InlineData("services.AddMvcCore().AddMvcOptions(o => o.SuppressAsyncSuffixInActionNames = false);", "/api/Reports/MonthlyAsync")]
    [InlineData("services.AddOptions<MvcOptions>().PostConfigure(o => o.SuppressAsyncSuffixInActionNames = false);", "/api/Reports/MonthlyAsync")]
    [InlineData("services.ConfigureOptions<Setup>();", "/api/Reports/MonthlyAsync")]
    [InlineData("services.Configure<MvcOptions>(\"other\", o => o.SuppressAsyncSuffixInActionNames = false);", "/api/Reports/Monthly")]
    [InlineData("Platform.Setup.AddPlatform(services);", "/api/Reports/MonthlyAsync")]
    public async Task What_The_Startup_Code_Says_About_The_Suffix_Is_What_The_Client_Requests(string setup, string path)
    {
        var source = InlineBackends.RouteTokens.Replace("namespace Backend;", $$"""
            using Microsoft.Extensions.DependencyInjection;
            using Microsoft.Extensions.Options;

            namespace Backend;

            public static class Startup
            {
                public static void Configure(IServiceCollection services)
                {
                    {{setup}}
                }
            }

            {{(setup.Contains("<Setup>", StringComparison.Ordinal) ? "public sealed class Setup : IConfigureOptions<MvcOptions> { public void Configure(MvcOptions options) => options.SuppressAsyncSuffixInActionNames = false; }" : "")}}
            """, StringComparison.Ordinal);

        var client = InlineDotNetClient.Generate(source, library: Platform);
        await using var backend = await InlineBackend.HostAsync(source, library: Platform);

        Assert.Equal($"GET {path} → MonthlyAsync", await client.CallAsync(backend, "ReportsClient", "MonthlyAsync"));
        Assert.DoesNotContain(client.Diagnostics, d => d.Code == "SW2040");
    }

    private static readonly Lazy<InlineDotNetClient> Default = new(() => InlineDotNetClient.Generate(InlineBackends.RouteTokens));
}
