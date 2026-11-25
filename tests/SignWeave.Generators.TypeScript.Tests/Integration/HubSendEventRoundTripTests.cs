using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #63: the generated TypeScript hub client receives the events a plain hub declares with
/// <c>[HubSendEvent]</c> and sends with <c>SendAsync</c>. What SignalR sends is pinned by the
/// test of the same name in the .NET generator's tests.
/// </summary>
public sealed class HubSendEventRoundTripTests
{
    [Fact]
    public void A_Declared_Event_Is_A_Typed_Subscription_Under_The_Name_The_Hub_Sends()
    {
        var hub = RecordedRequests.Generate(InlineBackend.Compile(HubBackends.SendEvents)).Single(f => f.RelativePath == "hub-client.ts").Contents;

        Assert.Contains("    onMessageReceived(handler: (payload: ChatMessage) => void): Unsubscribe;", hub, StringComparison.Ordinal);
        Assert.Contains("    onUserJoined(handler: (payload1: string, payload2: number) => void): Unsubscribe;", hub, StringComparison.Ordinal);
        Assert.Contains("connection.on(\"userJoined\", wrapped);", hub, StringComparison.Ordinal);
        Assert.Contains("    onCleared(handler: () => void): Unsubscribe;", hub, StringComparison.Ordinal);
    }

    [TypeScriptFact]
    public async Task The_Client_Receives_The_Declared_Events()
    {
        var lines = await HubRoundTrip.RunAsync(
            HubBackends.SendEvents,
            """import { createChatHubClient, createLegacyHubClient } from "./hub-client";""",
            """
            const connection = connect("/hubs/chat");
            const chat = createChatHubClient(connection);
            const message = new Promise<string>(resolve => chat.onMessageReceived(m => resolve(`${m.author}: ${m.text}`)));
            const joined = new Promise<string>(resolve => chat.onUserJoined((name, count) => resolve(`${name} ${count}`)));
            const cleared = new Promise<string>(resolve => chat.onCleared(() => resolve("cleared")));
            await connection.start();
            await chat.send({ author: "ann", text: "hi" });
            print(await message);
            print(await joined);
            print(await cleared);

            const other = connect("/hubs/legacy");
            const legacy = createLegacyHubClient(other);
            const notified = new Promise<string>(resolve => legacy.onNotify(resolve));
            await other.start();
            await legacy.run();
            print(await notified);
            """);

        Assert.Equal(["ann: hi", "ann 2", "cleared", "legacy"], lines);
    }
}
