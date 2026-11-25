using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #253: what SignalR does with a hub method that is generic or has a parameter passed by
/// reference: it refuses the hub when <c>MapHub</c> runs, so the application does not start. A
/// <c>params</c> array is an ordinary parameter. The extractor's side is
/// <c>RefusedHubMethodTests</c>; here the generated client of such a hub compiles without the method.
/// </summary>
public sealed class RefusedHubMethodPremiseTests
{
    private static string Backend(string member) => """
        using Microsoft.AspNetCore.Builder;
        using Microsoft.AspNetCore.SignalR;
        using Microsoft.Extensions.DependencyInjection;

        namespace Backend;

        public static class Startup
        {
            public static void Configure(IServiceCollection services) => services.AddSignalR();
            public static void Map(WebApplication app) => app.MapHub<OddHub>("/hubs/odd");
        }

        public interface IOddEvents { }

        public class OddHub : Hub<IOddEvents>
        {
            public string Ping() => "pong";
            MEMBER
        }
        """.Replace("MEMBER", member, StringComparison.Ordinal);

    [Theory]
    [InlineData("public Task<T> Echo<T>(T value) => Task.FromResult(value);", "NotSupportedException: Method 'Echo' is a generic method which is not supported on a Hub.")]
    [InlineData("public bool TryGet(string key, out string value) { value = key; return true; }", "ArgumentException: Type must not be ByRef (Parameter 'type')")]
    [InlineData("public void Bump(ref int n) { n++; }", "ArgumentException: Type must not be ByRef (Parameter 'type')")]
    [InlineData("public int Read(in int n) => n;", "ArgumentException: Type must not be ByRef (Parameter 'type')")]
    [InlineData("public int Look(ref readonly int n) => n;", "ArgumentException: Type must not be ByRef (Parameter 'type')")]
    public async Task SignalR_Refuses_The_Hub_When_It_Is_Mapped(string member, string refusal)
    {
        var failure = await Record.ExceptionAsync(() => InlineBackend.HostAsync(Backend(member), listen: true));

        Assert.NotNull(failure);
        var cause = failure.GetBaseException();
        Assert.Equal(refusal, $"{cause.GetType().Name}: {cause.Message}");
    }

    [Fact(Timeout = 30_000)]
    public async Task A_Params_Array_Is_One_Argument()
    {
        await using var backend = await InlineBackend.HostAsync(Backend("public int Sum(params int[] n) => n.Sum();"), listen: true);
        await using var connection = await InlineHubClient.ConnectAsync(backend, "/hubs/odd");

        Assert.Equal("3", await InlineHubClient.InvokeAsync<int>(connection, "Sum", new[] { 1, 2 }));
    }

    [Fact]
    public void The_Client_Of_Such_A_Hub_Compiles_Without_The_Method()
    {
        var client = InlineHubClient.Generate(Backend("public Task<T> Echo<T>(T value) => Task.FromResult(value); public void Bump(ref int n) { n++; }"));

        Assert.Equal(["Ping"], Assert.Single(client.Model.Hubs).ServerMethods.Select(m => m.Name));
        Assert.Equal(["OddHub.Bump", "OddHub.Echo"], client.Diagnostics.Where(d => d.Code == "SW3004").Select(d => d.Subject).Order(StringComparer.Ordinal));
        Assert.DoesNotContain("EchoAsync", client.HubClients, StringComparison.Ordinal);
    }
}
