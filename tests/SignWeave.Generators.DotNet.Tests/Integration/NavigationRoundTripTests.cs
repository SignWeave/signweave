using System.Net;
using SignWeave.Core.Diagnostics;
using SignWeave.Generators.DotNet.Tests.Fixtures;
using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #335: a redirect, a challenge, a sign-in or a sign-out keeps its method, and the call still
/// works. Measured against a hosted backend with the cookie scheme and the generated client over an
/// <see cref="HttpClient"/> as it is by default: it follows redirects and keeps cookies. A sign-in
/// sets its cookie and the next call is authenticated; what a followed redirect's target answers is
/// what arrives; a 3xx arm arrives only where redirects are not followed.
/// </summary>
public sealed class NavigationRoundTripTests
{
    private static readonly Lazy<InlineDotNetClient> Client = new(() => InlineDotNetClient.Generate(NavigationBackends.Lobby));

    private static async Task<object> CallAsync(HttpClient http, string client, string method, params object?[] arguments)
    {
        var type = Client.Value.Type(client);
        var task = (Task)type.GetMethod(method)!.Invoke(Activator.CreateInstance(type, http, null), [.. arguments, CancellationToken.None])!;
        await task;
        return GeneratedResults.ResultOf(task)!;
    }

    /// <summary>The arm, its status and what it carries, e.g. <c>Unexpected 401</c> or <c>Ok 200 Lantern { … }</c>.</summary>
    private static string Describe(object result)
    {
        var arm = result.GetType().Name;
        var value = result.GetType().GetProperty("Value")?.GetValue(result);
        var status = value?.GetType().GetProperty("Status")?.GetValue(value) ?? result.GetType().GetProperty("Status")?.GetValue(result);
        var body = value is null || value.GetType().GetProperty("Status") is not null ? null : value;
        return string.Join(" ", new[] { arm, status?.ToString(), body?.ToString() }.Where(p => !string.IsNullOrEmpty(p)));
    }

    [Fact]
    public void Each_Operation_Keeps_Its_Method_And_Is_SW2028()
    {
        var client = Client.Value;

        Assert.Equal(["EnterAndSeeAsync", "EnterAsync", "HandoffAsync", "LandingAsync", "LeaveAsync", "OnwardAsync", "WhoAsync"], client.Methods("LobbyClient"));
        Assert.Contains("HandoffUrl", client.UrlMethods("LobbyClient"));
        Assert.Equal(
            ["Front.Handoff", "Lobby.Enter", "Lobby.EnterAndSee", "Lobby.Handoff", "Lobby.Leave", "Lobby.Onward"],
            client.Diagnostics.Where(d => d.Descriptor == DiagnosticCatalog.NavigationResult).Select(d => d.Subject).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void The_Classification_Leaves_The_Client_As_It_Was()
    {
        // Forced to what the HTTP methods say, as before #335: the .NET client is the same, byte for byte.
        var forced = InlineDotNetClient.Generate(NavigationBackends.Lobby, SignWeave.Config.ConfigLoader.Parse("""
            operations:
              queries:
                - Backend.LobbyController.Handoff
                - Backend.LobbyController.Onward
                - Backend.FrontController.Handoff
            """));

        // The classifications differ: three mutations by their navigations, queries by the patterns.
        Assert.Equal(3, Client.Value.Diagnostics.Count(d => d.Descriptor == DiagnosticCatalog.NavigationResult && d.Message.Contains("TanStack", StringComparison.Ordinal)));
        Assert.DoesNotContain(forced.Diagnostics, d => d.Message.Contains("TanStack", StringComparison.Ordinal));
        Assert.Equal(forced.Files.Select(f => (f.RelativePath, f.Contents)), Client.Value.Files.Select(f => (f.RelativePath, f.Contents)));
    }

    [Fact]
    public async Task A_Sign_In_Sets_Its_Cookie_And_A_Sign_Out_Clears_It()
    {
        await using var backend = await InlineBackend.HostAsync(NavigationBackends.Lobby, listen: true);
        using var http = new HttpClient(new HttpClientHandler()) { BaseAddress = new Uri(backend.BaseUrl + "/") };

        var before = await CallAsync(http, "LobbyClient", "WhoAsync");
        var entered = await CallAsync(http, "LobbyClient", "EnterAsync", "ann");
        var who = await CallAsync(http, "LobbyClient", "WhoAsync");
        var left = await CallAsync(http, "LobbyClient", "LeaveAsync");
        var after = await CallAsync(http, "LobbyClient", "WhoAsync");

        Assert.Equal("Unauthorized 401", Describe(before));
        Assert.Equal("Ok 200", Describe(entered));
        Assert.Equal("Ok 200 Lantern { Id = 1, Name = ann }", Describe(who));
        Assert.Equal("Ok 200", Describe(left));
        Assert.Equal("Unauthorized 401", Describe(after));
    }

    [Fact]
    public async Task A_Followed_Redirect_Arrives_As_What_The_Target_Answers()
    {
        await using var backend = await InlineBackend.HostAsync(NavigationBackends.Lobby, listen: true);
        using var http = new HttpClient(new HttpClientHandler()) { BaseAddress = new Uri(backend.BaseUrl + "/") };

        var lines = new List<string>
        {
            // The sign-in redirects to who, which the client follows with the cookie: who's answer.
            Describe(await CallAsync(http, "LobbyClient", "EnterAndSeeAsync", "bea")),
            Describe(await CallAsync(http, "LobbyClient", "OnwardAsync")),
            // An API endpoint's challenge is no redirect: 401, which no arm declares.
            Describe(await CallAsync(http, "LobbyClient", "HandoffAsync")),
            // A plain controller's challenge redirects to a login page this backend has not: its 404 is the NotFound arm.
            Describe(await CallAsync(http, "FrontClient", "HandoffAsync")),
        };

        Assert.Equal(["Ok 200 {\"id\":1,\"name\":\"bea\"}", "Ok 200 {\"id\":2,\"name\":\"lit\"}", "Unexpected 401", "NotFound 404"], lines);
    }

    [Fact]
    public async Task The_3xx_Arm_Arrives_Where_Redirects_Are_Not_Followed()
    {
        await using var backend = await InlineBackend.HostAsync(NavigationBackends.Lobby, listen: true);
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { BaseAddress = new Uri(backend.BaseUrl + "/") };

        var handoff = await CallAsync(http, "FrontClient", "HandoffAsync");
        var url = (Uri)Client.Value.Type("FrontClient").GetMethod("HandoffUrl")!.Invoke(Activator.CreateInstance(Client.Value.Type("FrontClient"), http, null), [])!;

        Assert.Equal("Status302 302", Describe(handoff));
        Assert.Equal(backend.BaseUrl + "/front/handoff", url.ToString());
        Assert.Equal(HttpStatusCode.Found, (await http.GetAsync(url)).StatusCode);
    }
}
