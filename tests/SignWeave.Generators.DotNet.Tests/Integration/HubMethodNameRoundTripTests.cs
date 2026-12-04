using Microsoft.AspNetCore.SignalR.Client;
using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #174: the name SignalR calls a hub method and an event by. Pinned with a connection of the
/// test's own against <see cref="HubBackends.MethodNames"/>, then held to the generated façade.
/// </summary>
public sealed class HubMethodNameRoundTripTests
{
    private static readonly Lazy<InlineHubClient> Client = new(() => InlineHubClient.Generate(HubBackends.MethodNames));

    [Fact(Timeout = 30_000)]
    public async Task SignalR_Calls_A_Method_By_Its_HubMethodName_And_Keeps_An_Async_Suffix()
    {
        await using var backend = await InlineBackend.HostAsync(HubBackends.MethodNames, listen: true);
        await using var connection = await InlineHubClient.ConnectAsync(backend, "hubs/feed");

        Assert.Equal("7", await InlineHubClient.InvokeAsync<int>(connection, "ticks"));
        Assert.StartsWith("error: ", await InlineHubClient.InvokeAsync<int>(connection, "Counter"));
        // The suffix is part of the name: SignalR strips nothing.
        Assert.Equal("load", await InlineHubClient.InvokeAsync<string>(connection, "LoadAsync"));
        Assert.StartsWith("error: ", await InlineHubClient.InvokeAsync<string>(connection, "Load"));
        // [ClientRename] is the client's name only.
        Assert.Equal("original", await InlineHubClient.InvokeAsync<string>(connection, "wire"));
    }

    [Fact(Timeout = 30_000)]
    public async Task SignalR_Sends_An_Event_Of_The_Receiver_Interface_Under_Its_HubMethodName()
    {
        await using var backend = await InlineBackend.HostAsync(HubBackends.MethodNames, listen: true);
        await using var connection = await InlineHubClient.ConnectAsync(backend, "hubs/feed");
        var tock = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var ticked = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var plain = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        connection.On<int>("tock", tock.SetResult);
        connection.On<int>("Ticked", ticked.SetResult);
        connection.On<string>("Plain", plain.SetResult);

        await connection.InvokeAsync("Emit", 3);

        // Plain is sent after Ticked, on the same connection: once it is here, Ticked is not coming.
        Assert.Equal("p3", await plain.Task.WaitAsync(InlineHubClient.EventTimeout));
        Assert.Equal(3, await tock.Task.WaitAsync(InlineHubClient.EventTimeout));
        Assert.False(ticked.Task.IsCompleted);
    }

    [Theory(Timeout = 30_000)]
    [InlineData(nameof(HubBackends.Overloads), "Add")]
    [InlineData(nameof(HubBackends.SharedName), "Echo")]
    // The name of the method an override overrides: Send is "post" for SignalR.
    [InlineData(nameof(HubBackends.OverriddenNameTaken), "Post")]
    public async Task SignalR_Refuses_To_Start_A_Backend_Whose_Hub_Has_Two_Methods_Of_One_Name(string backendName, string name)
    {
        var source = (string)typeof(HubBackends).GetField(backendName)!.GetValue(null)!;

        // By overloading or by [HubMethodName], whose name counts without regard to case ("echo" and
        // Echo): MapHub throws, so the application does not start, whatever else the hub has.
        var thrown = await Assert.ThrowsAsync<System.Reflection.TargetInvocationException>(() => InlineBackend.HostAsync(source, listen: true));
        var refused = Assert.IsType<NotSupportedException>(thrown.InnerException);
        Assert.Equal($"Duplicate definitions of '{name}'. Overloading is not supported.", refused.Message);
    }

    [Theory]
    [InlineData(nameof(HubBackends.Overloads), "Twice", "TwiceHub.Add", new[] { "EchoAsync" })]
    [InlineData(nameof(HubBackends.SharedName), "Same", "SameHub.echo", new[] { "PingAsync" })]
    [InlineData(nameof(HubBackends.OverriddenNameTaken), "Taken", "TakenHub.post", new[] { "PingAsync" })]
    public void Two_Methods_Of_One_Name_Are_Left_Out_With_A_Warning(string backendName, string hub, string subject, string[] methods)
    {
        var source = (string)typeof(HubBackends).GetField(backendName)!.GetValue(null)!;
        var client = InlineHubClient.Generate(source);

        Assert.Equal(methods, client.Methods(hub));
        var warning = Assert.Single(client.Diagnostics, d => d.Code == "SW3004");
        Assert.Equal(subject, warning.Subject);
    }

    [Theory(Timeout = 30_000)]
    // An override without the attribute keeps the name of the method it overrides; one with an
    // attribute of its own has that name.
    [InlineData("post", "Send", "mid x")]
    [InlineData("second", "first", "mid")]
    public async Task SignalR_Calls_An_Override_By_The_Nearest_HubMethodName(string name, string unknown, string expected)
    {
        await using var backend = await InlineBackend.HostAsync(HubBackends.OverriddenNames, listen: true);
        await using var connection = await InlineHubClient.ConnectAsync(backend, "hubs/mid");
        object?[] arguments = name == "post" ? ["x"] : [];

        Assert.Equal(expected, await InlineHubClient.InvokeAsync<string>(connection, name, arguments));
        Assert.StartsWith("error: ", await InlineHubClient.InvokeAsync<string>(connection, unknown, arguments));
    }

    [Fact(Timeout = 30_000)]
    public async Task The_Facade_Invokes_An_Override_Under_The_Nearest_HubMethodName()
    {
        await using var backend = await InlineBackend.HostAsync(HubBackends.OverriddenNames, listen: true);
        await using var facade = InlineHubClient.Generate(HubBackends.OverriddenNames).Connect(backend);
        var hub = InlineHubClient.Hub(facade, "Mid");

        Assert.Equal("mid x", (string)await hub.SendAsync("x"));
        Assert.Equal("mid", (string)await hub.RenamedAsync());
    }

    /// <summary>A hub whose methods without a result have a <c>[HubMethodName]</c>.</summary>
    private const string Untyped = """
        using Microsoft.AspNetCore.Builder;
        using Microsoft.AspNetCore.SignalR;
        using Microsoft.Extensions.DependencyInjection;

        namespace Backend;

        public static class Startup
        {
            public static void Configure(IServiceCollection services) => services.AddSignalR();
            public static void Map(WebApplication app) => app.MapHub<PokeHub>("/hubs/poke");
        }

        public interface IPokeClient { Task Poked(int n); }

        public class PokeHub : Hub<IPokeClient>
        {
            [HubMethodName("poke")] public Task Push(int n) => Clients.Caller.Poked(n);
            [HubMethodName("nudge")] public void Nudge() { }
        }
        """;

    [Fact(Timeout = 30_000)]
    public async Task The_Facade_Invokes_A_Method_Without_A_Result_By_Its_HubMethodName()
    {
        // #283: the path without a result (InvokeAsync without a type argument). Under its C# name
        // the server answers "unknown hub method", and the call throws.
        await using var backend = await InlineBackend.HostAsync(Untyped, listen: true);
        await using var facade = InlineHubClient.Generate(Untyped).Connect(backend);
        var hub = InlineHubClient.Hub(facade, "Poke");

        await hub.PushAsync(3);
        await hub.NudgeAsync();
    }

    [Fact]
    public void The_Client_Calls_The_Names_SignalR_Uses()
    {
        var hub = Client.Value.HubClients;

        Assert.Contains("return await _connection.InvokeAsync<int>(\"ticks\", ct)", hub, StringComparison.Ordinal);
        Assert.Contains("return await _connection.InvokeAsync<string>(\"LoadAsync\", ct)", hub, StringComparison.Ordinal);
        Assert.Contains("return await _connection.InvokeAsync<string>(\"wire\", ct)", hub, StringComparison.Ordinal);
        Assert.Contains("var underlying = _connection.On<int>(\"tock\", handler);", hub, StringComparison.Ordinal);
    }

    [Fact]
    public void The_Client_Methods_Keep_Their_Names()
        => Assert.Equal(["CounterAsync", "EmitAsync", "FetchAsync", "LoadAsync", "OnPlain", "OnTicked"], Client.Value.Methods("Feed"));

    [Fact(Timeout = 30_000)]
    public async Task The_Facade_Invokes_And_Subscribes_Under_The_Names_SignalR_Uses()
    {
        await using var backend = await InlineBackend.HostAsync(HubBackends.MethodNames, listen: true);
        await using var facade = Client.Value.Connect(backend);
        var hub = InlineHubClient.Hub(facade, "Feed");
        var ticked = InlineHubClient.Next(hub, "OnTicked");

        Assert.Equal(7, (int)await hub.CounterAsync());
        Assert.Equal("load", (string)await hub.LoadAsync());
        Assert.Equal("original", (string)await hub.FetchAsync());
        await hub.EmitAsync(4);
        Assert.Equal("4", await ticked);
    }
}
