using Microsoft.AspNetCore.SignalR.Client;
using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #63: the events a hub sends with <c>SendAsync</c> and declares with <c>[HubSendEvent]</c>,
/// against <see cref="HubBackends.SendEvents"/>. The connection of the test's own shows what
/// arrives; the generated façade has to receive the same.
/// </summary>
public sealed class HubSendEventRoundTripTests
{
    private static readonly Lazy<InlineHubClient> Client = new(() => InlineHubClient.Generate(HubBackends.SendEvents));

    [Fact(Timeout = 30_000)]
    public async Task SignalR_Sends_What_SendAsync_Passes_Under_The_Name_It_Passes()
    {
        await using var backend = await InlineBackend.HostAsync(HubBackends.SendEvents, listen: true);
        await using var connection = await InlineHubClient.ConnectAsync(backend, "hubs/chat");
        var message = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var joined = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cleared = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        connection.On<System.Text.Json.JsonElement>("MessageReceived", m => message.SetResult(m.GetRawText()));
        connection.On<string, int>("userJoined", (name, count) => joined.SetResult($"{name} {count}"));
        connection.On("Cleared", cleared.SetResult);

        await connection.InvokeAsync("Send", new { author = "ann", text = "hi" });

        Assert.Equal("""{"author":"ann","text":"hi"}""", await message.Task.WaitAsync(InlineHubClient.EventTimeout));
        Assert.Equal("ann 2", await joined.Task.WaitAsync(InlineHubClient.EventTimeout));
        await cleared.Task.WaitAsync(InlineHubClient.EventTimeout);
    }

    [Fact]
    public void The_Declared_Events_Are_Subscriptions_Of_The_Client()
    {
        Assert.Equal(["OnCleared", "OnMessageReceived", "OnUserJoined", "SendAsync"], Client.Value.Methods("Chat"));
        // The receiver interface's event, and the declared one that it does not have.
        Assert.Equal(["OnExtra", "OnTyped", "RunAsync"], Client.Value.Methods("Mixed"));
        // [HubReceiver] on a base hub.
        Assert.Equal(["OnNotify", "RunAsync"], Client.Value.Methods("Legacy"));
        Assert.Equal(["RunAsync"], Client.Value.Methods("Silent"));
    }

    [Fact]
    public void An_Event_Declared_Twice_And_A_Plain_Hub_Without_Events_Are_Reported()
    {
        var hubWarnings = Client.Value.Diagnostics.Where(d => d.Code.StartsWith("SW3", StringComparison.Ordinal)).Select(d => $"{d.Code} {d.Subject}");

        Assert.Equal(["SW3005 MixedHub.Typed", "SW3006 SilentHub"], hubWarnings.Order(StringComparer.Ordinal));
    }

    [Fact(Timeout = 30_000)]
    public async Task The_Facade_Receives_The_Declared_Events()
    {
        await using var backend = await InlineBackend.HostAsync(HubBackends.SendEvents, listen: true);
        await using var facade = Client.Value.Connect(backend);
        var chat = InlineHubClient.Hub(facade, "Chat");
        var message = InlineHubClient.Next(chat, "OnMessageReceived");
        var joined = InlineHubClient.Next(chat, "OnUserJoined");
        var cleared = InlineHubClient.Next(chat, "OnCleared");

        await chat.SendAsync((dynamic)Activator.CreateInstance(Client.Value.Type("ChatMessage"), "ann", "hi")!);

        Assert.Equal("ChatMessage { Author = ann, Text = hi }", await message);
        Assert.Equal("ann 2", await joined);
        Assert.Equal("", await cleared);

        var mixed = InlineHubClient.Hub(facade, "Mixed");
        var typed = InlineHubClient.Next(mixed, "OnTyped");
        var extra = InlineHubClient.Next(mixed, "OnExtra");
        await mixed.RunAsync();
        Assert.Equal("t", await typed);
        Assert.Equal("3", await extra);

        var legacy = InlineHubClient.Hub(facade, "Legacy");
        var notify = InlineHubClient.Next(legacy, "OnNotify");
        await legacy.RunAsync();
        Assert.Equal("legacy", await notify);
    }
}
