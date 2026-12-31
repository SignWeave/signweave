using System.Text.Json;
using Microsoft.AspNetCore.SignalR.Client;
using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #175, the premise: what a hosted backend does with a stream (<c>IAsyncEnumerable&lt;T&gt;</c>,
/// <c>ChannelReader&lt;T&gt;</c>) inside a payload: in a hub method's result, in an event's
/// argument, in a hub method's parameter, and in a controller's response and request body.
/// </summary>
[Collection(AloneCollection.Name)]
public sealed class HubStreamPayloadPremiseTests
{
    private const string Source = """
        using System.Threading.Channels;
        using Microsoft.AspNetCore.Builder;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.AspNetCore.SignalR;
        using Microsoft.Extensions.DependencyInjection;

        namespace Backend;

        public static class Startup
        {
            public static void Configure(IServiceCollection services) => services.AddSignalR();
            public static void Map(WebApplication app) => app.MapHub<FeedHub>("/hubs/feed");
        }

        public record Wrapper(IAsyncEnumerable<int> Items);
        public record Piped(ChannelReader<int> Items);
        public record Nested(Wrapper Inner);

        public static class Numbers
        {
            public static async IAsyncEnumerable<int> Three()
            {
                for (var i = 1; i <= 3; i++)
                {
                    await Task.Yield();
                    yield return i;
                }
            }

            public static ChannelReader<int> Channel()
            {
                var channel = System.Threading.Channels.Channel.CreateUnbounded<int>();
                channel.Writer.TryWrite(1);
                channel.Writer.Complete();
                return channel.Reader;
            }

            public static async Task<string> Read(IAsyncEnumerable<int> items)
            {
                var all = new List<int>();
                await foreach (var item in items)
                    all.Add(item);
                return string.Join(",", all);
            }
        }

        public interface IFeedClient
        {
            Task Tick(IAsyncEnumerable<int> items);
            Task Wrapped(Wrapper wrapper);
        }

        public class FeedHub : Hub<IFeedClient>
        {
            public Wrapper Get() => new(Numbers.Three());
            public Nested GetNested() => new(new Wrapper(Numbers.Three()));
            public IAsyncEnumerable<int>[] Many() => [Numbers.Three()];
            public Piped GetPiped() => new(Numbers.Channel());
            public Task SendTick() => Clients.Caller.Tick(Numbers.Three());
            public Task SendWrapped() => Clients.Caller.Wrapped(new Wrapper(Numbers.Three()));
            public Task<string> Take(Wrapper wrapper) => Numbers.Read(wrapper.Items);
            public string Ping() => "pong";
        }

        [ApiController, Route("feed")]
        public class FeedController : ControllerBase
        {
            [HttpGet] public Wrapper Get() => new(Numbers.Three());
            [HttpGet("piped")] public Piped GetPiped() => new(Numbers.Channel());
            [HttpPost] public Task<string> Take(Wrapper wrapper) => Numbers.Read(wrapper.Items);
        }
        """;

    private static async Task<string> Invoke(HubConnection connection, string method, params object[] arguments)
    {
        try
        {
            return (await connection.InvokeCoreAsync<JsonElement>(method, arguments).WaitAsync(TimeSpan.FromSeconds(5))).GetRawText();
        }
        catch (Exception e) when (e is Microsoft.AspNetCore.SignalR.HubException or TimeoutException or TaskCanceledException or InvalidOperationException)
        {
            return $"{e.GetType().Name}: {e.Message} (connection {await StateAfterFailure(connection)})";
        }
    }

    /// <summary>
    /// The state of a connection after a call that failed. Where the server closed the connection,
    /// SignalR ends the calls first and sets the state afterwards, so a <c>Connected</c> is asked
    /// again for about two seconds. A connection that stays up is still reported as that.
    /// </summary>
    private static async Task<HubConnectionState> StateAfterFailure(HubConnection connection)
    {
        for (var i = 0; i < 100 && connection.State == HubConnectionState.Connected; i++)
            await Task.Delay(20);
        return connection.State;
    }

    /// <summary>
    /// The hub closes the connection for an async stream in a result (a member, a member of a
    /// member, an element) and in an event's argument (itself, or a member), and nothing arrives.
    /// It reads one in a parameter from an array. A controller writes one as an array and reads
    /// one from an array. A <c>ChannelReader&lt;T&gt;</c> in a payload is no stream to either:
    /// its properties are written as an object.
    /// </summary>
    [Fact(Timeout = 60_000)]
    public async Task A_Stream_In_A_Payload_Closes_A_Hubs_Connection_And_Is_An_Array_Elsewhere()
    {
        await using var backend = await InlineBackend.HostAsync(Source, listen: true);
        var lines = new List<string>();

        foreach (var method in new[] { "Get", "GetNested", "Many", "GetPiped" })
        {
            await using var connection = await InlineHubClient.ConnectAsync(backend, "hubs/feed");
            lines.Add($"hub {method}: {await Invoke(connection, method)}; then Ping: {await Invoke(connection, "Ping")}");
        }

        foreach (var (method, @event) in new[] { ("SendTick", "Tick"), ("SendWrapped", "Wrapped") })
        {
            await using var connection = await InlineHubClient.ConnectAsync(backend, "hubs/feed");
            var received = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            connection.On<JsonElement>(@event, e => received.TrySetResult(e.GetRawText()));
            var invoked = await Invoke(connection, method);
            var arrived = await Task.WhenAny(received.Task, Task.Delay(2000)) == received.Task ? await received.Task : "nothing";
            lines.Add($"event {@event}: invoke {invoked}; received {arrived}; connection {connection.State}");
        }

        await using (var connection = await InlineHubClient.ConnectAsync(backend, "hubs/feed"))
            lines.Add($"hub Take: {await Invoke(connection, "Take", JsonDocument.Parse("""{"items":[1,2,3]}""").RootElement)}");

        lines.Add("rest get: " + await backend.GetAsync("feed"));
        lines.Add("rest piped: " + await backend.GetAsync("feed/piped"));
        lines.Add("rest take: " + await backend.SendAsync("POST", "feed", """{"items":[1,2,3]}"""));

        const string Closed = "HubException: The server closed the connection with the following error: Connection closed with an error. (connection Disconnected)";
        const string Inactive = "InvalidOperationException: The 'InvokeCoreAsync' method cannot be called if the connection is not active (connection Disconnected)";
        Assert.Equal(
            [
                $"hub Get: {Closed}; then Ping: {Inactive}",
                $"hub GetNested: {Closed}; then Ping: {Inactive}",
                $"hub Many: {Closed}; then Ping: {Inactive}",
                $"event Tick: invoke {Closed}; received nothing; connection Disconnected",
                $"event Wrapped: invoke {Closed}; received nothing; connection Disconnected",
                """hub Take: "1,2,3" """.TrimEnd(),
                """rest get: 200 {"items":[1,2,3]}""",
                "rest take: 200 1,2,3",
            ],
            lines.Where(l => !l.Contains("piped", StringComparison.OrdinalIgnoreCase)));

        // A channel's reader is an object of its properties, a task's id among them.
        var hubPiped = lines.Single(l => l.StartsWith("hub GetPiped", StringComparison.Ordinal));
        Assert.StartsWith("""hub GetPiped: {"items":{"completion":{""", hubPiped, StringComparison.Ordinal);
        Assert.EndsWith(""" "canCount":true,"canPeek":true,"count":1}}; then Ping: "pong" """.Trim(), hubPiped, StringComparison.Ordinal);
        Assert.StartsWith("""rest piped: 200 {"items":{"completion":{""", lines.Single(l => l.StartsWith("rest piped", StringComparison.Ordinal)), StringComparison.Ordinal);
    }
}
