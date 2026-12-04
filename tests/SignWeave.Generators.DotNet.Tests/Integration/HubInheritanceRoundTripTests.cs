using Microsoft.AspNetCore.SignalR.Client;
using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #69: the methods a hub has from its base classes, and the events its receiver interface has
/// from the interfaces it extends. Pinned with a connection of the test's own against
/// <see cref="HubBackends.Inheritance"/>, then held to the generated façade.
/// </summary>
public sealed class HubInheritanceRoundTripTests
{
    private static readonly Lazy<InlineHubClient> Client = new(() => InlineHubClient.Generate(HubBackends.Inheritance));

    [Theory(Timeout = 30_000)]
    // Public instance methods of a base hub, generic and abstract ones too, in their most derived form.
    [InlineData("hubs/derived", "Join", "join g")]
    [InlineData("hubs/derived", "Greet", "derived greet")]
    [InlineData("hubs/derived", "Shape", "derived shape")]
    [InlineData("hubs/derived", "named", "named")]
    [InlineData("hubs/derived", "Ping", "1")]
    // [ClientExclude] is the client's: SignalR calls the method all the same.
    [InlineData("hubs/derived", "Skipped", "skipped")]
    // Not a hub method: static, protected, internal, an override of a method of object, and
    // the methods of Hub itself.
    [InlineData("hubs/derived", "Static", "error")]
    [InlineData("hubs/derived", "Protected", "error")]
    [InlineData("hubs/derived", "Internal", "error")]
    [InlineData("hubs/derived", "ToString", "error")]
    [InlineData("hubs/derived", "GetHashCode", "error")]
    [InlineData("hubs/plain", "Dispose", "error")]
    [InlineData("hubs/plain", "OnConnectedAsync", "error")]
    [InlineData("hubs/plain", "OnDisconnectedAsync", "error")]
    public async Task SignalR_Calls_The_Public_Instance_Methods_Of_The_Hub_And_Its_Base_Classes(string path, string method, string expected)
    {
        await using var backend = await InlineBackend.HostAsync(HubBackends.Inheritance, listen: true);
        await using var connection = await InlineHubClient.ConnectAsync(backend, path);

        var arguments = method == "Join" ? new object?[] { "g" } : method == "OnDisconnectedAsync" ? [null] : [];
        var answer = await InlineHubClient.InvokeAsync<object>(connection, method, arguments);

        Assert.Equal(expected, answer.StartsWith("error: ", StringComparison.Ordinal) ? "error" : answer.Trim('"'));
    }

    [Fact(Timeout = 30_000)]
    public async Task SignalR_Refuses_A_Hub_That_Hides_A_Method_Of_Its_Base_Hub()
    {
        // Reflection lists the base's method next to the one that hides it with new, so SignalR
        // sees two methods of one name.
        var thrown = await Assert.ThrowsAsync<System.Reflection.TargetInvocationException>(() => InlineBackend.HostAsync(HubBackends.Hiding, listen: true));
        var refused = Assert.IsType<NotSupportedException>(thrown.InnerException);
        Assert.Equal("Duplicate definitions of 'Hidden'. Overloading is not supported.", refused.Message);
    }

    [Fact]
    public void A_Method_That_Hides_One_Of_A_Base_Hub_Is_Left_Out_With_A_Warning()
    {
        var client = InlineHubClient.Generate(HubBackends.Hiding);

        Assert.Equal(["PingAsync"], client.Methods("Hiding"));
        Assert.Equal("HidingHub.Hidden", Assert.Single(client.Diagnostics, d => d.Code == "SW3004").Subject);
    }

    [Fact(Timeout = 30_000)]
    public async Task SignalR_Sends_The_Events_Of_The_Interfaces_The_Receiver_Interface_Extends()
    {
        await using var backend = await InlineBackend.HostAsync(HubBackends.Inheritance, listen: true);
        await using var connection = await InlineHubClient.ConnectAsync(backend, "hubs/derived");
        var notice = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var tick = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        connection.On<string>("Notice", notice.SetResult);
        connection.On<int>("Tick", tick.SetResult);

        await connection.InvokeAsync("Announce", "hello");
        await connection.InvokeAsync("Count", 5);

        Assert.Equal("hello", await notice.Task.WaitAsync(InlineHubClient.EventTimeout));
        Assert.Equal(5, await tick.Task.WaitAsync(InlineHubClient.EventTimeout));
    }

    [Fact]
    public void The_Client_Has_The_Methods_SignalR_Calls_And_The_Inherited_Events()
        => Assert.Equal(
            ["AnnounceAsync", "CountAsync", "GreetAsync", "JoinAsync", "OnNotice", "OnTick", "PingAsync", "ShapeAsync", "WithNameAsync"],
            Client.Value.Methods("Derived"));

    [Fact(Timeout = 30_000)]
    public async Task The_Facade_Calls_The_Inherited_Methods_And_Receives_The_Inherited_Events()
    {
        await using var backend = await InlineBackend.HostAsync(HubBackends.Inheritance, listen: true);
        await using var facade = Client.Value.Connect(backend);
        var hub = InlineHubClient.Hub(facade, "Derived");
        var notice = InlineHubClient.Next(hub, "OnNotice");
        var tick = InlineHubClient.Next(hub, "OnTick");

        Assert.Equal("join g", (string)await hub.JoinAsync("g"));
        Assert.Equal("derived greet", (string)await hub.GreetAsync());
        Assert.Equal("derived shape", (string)await hub.ShapeAsync());
        Assert.Equal("named", (string)await hub.WithNameAsync());
        await hub.AnnounceAsync("hello");
        await hub.CountAsync(5);
        Assert.Equal("hello", await notice);
        Assert.Equal("5", await tick);
    }
}
