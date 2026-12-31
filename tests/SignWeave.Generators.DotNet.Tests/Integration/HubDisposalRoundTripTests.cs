using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Http.Connections.Client;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #410: the disposal of the façade ends the starts of its hubs that are under way, and the token
/// of a caller ends its own, wherever the start waits: for the token of
/// <c>AccessTokenProvider</c>, for the negotiation, or for the transport.
/// <see cref="GeneratedHubLifecycleTests"/> has the ways to start one hub client, and its gate.
/// </summary>
public sealed class HubDisposalRoundTripTests
{
    private const string Source = """
        using Microsoft.AspNetCore.Builder;
        using Microsoft.AspNetCore.SignalR;
        using Microsoft.Extensions.DependencyInjection;

        namespace Backend;

        public static class Startup
        {
            public static void Configure(IServiceCollection services) => services.AddSignalR();
            public static void Map(WebApplication app)
            {
                app.MapHub<LanternHub>("/hubs/lantern");
                app.MapHub<HarbourHub>("/hubs/harbour");
            }
        }

        public interface IEvents { }

        public class LanternHub : Hub<IEvents>
        {
            public int Count() => 1;

            /// <summary>The network fails: the client loses the connection and connects again by itself.</summary>
            public void Drop() => Context.GetHttpContext()!.Abort();
        }

        public class HarbourHub : Hub<IEvents> { public int Count() => 2; }
        """;

    private static readonly Lazy<InlineHubClient> Client = new(() => InlineHubClient.Generate(Source));

    /// <summary>What a broken disposal costs a test; one that works takes milliseconds.</summary>
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    [Fact(Timeout = 60_000)]
    public async Task The_Facade_Ends_The_Starts_Of_All_Its_Hubs_At_A_Server_That_Never_Answers()
    {
        using var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        var facade = Client.Value.Connect(new Uri($"http://127.0.0.1:{((IPEndPoint)server.LocalEndpoint).Port}/"));

        Task lantern = InlineHubClient.Hub(facade, "Lantern").StartAsync(CancellationToken.None);
        using var first = await server.AcceptSocketAsync().WaitAsync(Limit);
        Task harbour = InlineHubClient.Hub(facade, "Harbour").CountAsync(CancellationToken.None);
        using var second = await server.AcceptSocketAsync().WaitAsync(Limit);

        await facade.DisposeAsync().AsTask().WaitAsync(Limit);

        await Assert.ThrowsAsync<ObjectDisposedException>(() => lantern.WaitAsync(Limit));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => harbour.WaitAsync(Limit));
    }

    [Theory(Timeout = 60_000)]
    [InlineData("token")]
    [InlineData("negotiation")]
    [InlineData("transport")]
    public async Task The_Disposal_Ends_A_Start_Wherever_It_Waits(string waitsFor)
    {
        var (facade, waiting) = ConnectToSilence(waitsFor);
        Task starting = InlineHubClient.Hub(facade, "Lantern").StartAsync(CancellationToken.None);
        await waiting.WaitAsync(Limit);

        await facade.DisposeAsync().AsTask().WaitAsync(Limit);

        var cutOff = await Assert.ThrowsAsync<ObjectDisposedException>(() => starting.WaitAsync(Limit));
        Assert.Contains("LanternHubClient was disposed while its connection was starting", cutOff.Message, StringComparison.Ordinal);
        Assert.NotNull(cutOff.InnerException); // SignalR's own, of whatever type
    }

    [Theory(Timeout = 60_000)]
    [InlineData("token")]
    [InlineData("negotiation")]
    // SignalR throws an AggregateException for it: "Unable to connect to the server with any of the available transports".
    [InlineData("transport")]
    public async Task The_Callers_Token_Ends_Its_Start_Wherever_It_Waits(string waitsFor)
    {
        var (facade, waiting) = ConnectToSilence(waitsFor);
        using var caller = new CancellationTokenSource();
        Task starting = InlineHubClient.Hub(facade, "Lantern").StartAsync(caller.Token);
        await waiting.WaitAsync(Limit);

        caller.Cancel();

        var cancelled = await Assert.ThrowsAsync<TaskCanceledException>(() => starting.WaitAsync(Limit));
        Assert.Equal(caller.Token, cancelled.CancellationToken);
        await facade.DisposeAsync().AsTask().WaitAsync(Limit);
    }

    /// <summary>
    /// The disposal cancels the token a provider got, and with it runs what the application
    /// registered there. The usual one is <c>ct.Register(() => signIn.SetCanceled())</c>, which
    /// nobody disposes: it throws when the sign-in is over and the start is not.
    /// </summary>
    [Fact(Timeout = 60_000)]
    public async Task A_Callback_Of_The_Provider_That_Throws_Does_Not_Keep_The_Connection_From_Its_Disposal()
    {
        var (facade, waiting) = ConnectToSilence("negotiation", ct =>
        {
            ct.Register(() => throw new InvalidOperationException("the provider's callback"));
            return Task.FromResult<string?>("t");
        });
        object hub = InlineHubClient.Hub(facade, "Lantern");
        Task starting = ((dynamic)hub).StartAsync(CancellationToken.None);
        await waiting.WaitAsync(Limit);

        var thrown = await Assert.ThrowsAsync<AggregateException>(() => facade.DisposeAsync().AsTask().WaitAsync(Limit));

        Assert.All(thrown.Flatten().InnerExceptions, e => Assert.Equal("the provider's callback", e.Message));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => starting.WaitAsync(Limit));
        // SignalR's connection is disposed, not only cut off: a second DisposeAsync would do nothing.
        var connection = (HubConnection)hub.GetType().GetField("_connection", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(hub)!;
        await Assert.ThrowsAsync<ObjectDisposedException>(() => connection.StartAsync().WaitAsync(Limit));
    }

    /// <summary>
    /// #416: callers that pass the check for a disposed client just before the disposal, and come to
    /// the gate behind it. A race gets them there only now and then, so the test holds the gate
    /// meanwhile and shows them the client as it was before. Each has to get the gate and find the
    /// client disposed; one that the gate never reaches waits for ever.
    /// </summary>
    [Fact(Timeout = 60_000)]
    public async Task Calls_That_Come_To_The_Gate_Behind_The_Disposal_All_End()
    {
        var (facade, _) = ConnectToSilence("negotiation");
        object hub = InlineHubClient.Hub(facade, "Lantern");
        FieldInfo Field(string name) => hub.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!;
        var gate = (SemaphoreSlim)Field("_connectGate").GetValue(hub)!;
        await gate.WaitAsync();

        var disposal = facade.DisposeAsync().AsTask();
        Field("_disposed").SetValue(hub, 0);
        string[] ways = ["StartAsync", "CountAsync", "RestartAsync"];
        var calls = Enumerable.Range(0, 8).Select(i => (Task)hub.GetType().GetMethod(ways[i % ways.Length])!.Invoke(hub, [CancellationToken.None])!).ToArray();
        Field("_disposed").SetValue(hub, 1);
        Assert.False(disposal.IsCompleted || calls.Any(c => c.IsCompleted));
        gate.Release();

        await disposal.WaitAsync(Limit);
        foreach (var call in calls)
            await Assert.ThrowsAsync<ObjectDisposedException>(() => call.WaitAsync(Limit));
    }

    /// <summary>
    /// What a start asks the options for can end the client, as a provider does whose login has
    /// expired. It must not wait for that: the disposal waits for the start, and the start for it.
    /// </summary>
    [Theory(Timeout = 60_000)]
    [InlineData("AccessTokenProvider")]
    [InlineData("HttpMessageHandler")]
    public async Task What_A_Start_Asks_For_May_Begin_The_Disposal(string callback)
    {
        await using var backend = await InlineBackend.HostAsync(Source);
        IAsyncDisposable facade = null!;
        Task? disposal = null;
        facade = Client.Value.Connect(backend.BaseAddress, options =>
        {
            options.HttpMessageHandler = (Func<HttpMessageHandler>)(() =>
            {
                if (callback == "HttpMessageHandler")
                    disposal = facade.DisposeAsync().AsTask();
                return backend.CreateHandler();
            });
            options.AccessTokenProvider = (Func<CancellationToken, Task<string?>>)(_ =>
            {
                if (callback == "AccessTokenProvider")
                    disposal = facade.DisposeAsync().AsTask();
                return Task.FromResult<string?>("t");
            });
        });
        Task starting = InlineHubClient.Hub(facade, "Lantern").StartAsync(CancellationToken.None);

        await Assert.ThrowsAsync<ObjectDisposedException>(() => starting.WaitAsync(Limit));
        await disposal!.WaitAsync(Limit);
    }

    /// <summary>
    /// What the reference says of a provider that is asked during an automatic reconnect: there is
    /// no start whose token it could get, so the disposal waits until it has answered.
    /// </summary>
    [Fact(Timeout = 60_000)]
    public async Task A_Provider_Asked_During_An_Automatic_Reconnect_Gets_No_Token_And_Holds_The_Disposal()
    {
        await using var backend = await InlineBackend.HostAsync(Source, listen: true);
        var connected = false;
        var asked = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var answer = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var facade = Client.Value.Connect(backend, options =>
            options.AccessTokenProvider = (Func<CancellationToken, Task<string?>>)(ct =>
            {
                if (!Volatile.Read(ref connected))
                    return Task.FromResult<string?>(null);
                asked.TrySetResult(ct);
                return answer.Task;
            }));
        try
        {
            var hub = InlineHubClient.Hub(facade, "Lantern");
            await ((Task)hub.StartAsync(CancellationToken.None)).WaitAsync(Limit);
            Volatile.Write(ref connected, true);
            Task drop = hub.DropAsync(CancellationToken.None);
            await Record.ExceptionAsync(() => drop.WaitAsync(Limit)); // its connection is gone

            Assert.False((await asked.Task.WaitAsync(Limit)).CanBeCanceled);
            var disposal = facade.DisposeAsync().AsTask();
            Assert.NotSame(disposal, await Task.WhenAny(disposal, Task.Delay(TimeSpan.FromMilliseconds(300))));
            answer.SetResult(null);
            await disposal.WaitAsync(Limit);
            Assert.Equal(HubConnectionState.Disconnected, (HubConnectionState)hub.State);
        }
        finally
        {
            answer.TrySetResult(null);
        }
    }

    /// <summary>
    /// The façade over a backend that says nothing at one point of a start, and the task that
    /// completes when the start waits there. What waits does so until its token is cancelled.
    /// </summary>
    private static (IAsyncDisposable Facade, Task Waiting) ConnectToSilence(string waitsFor, Func<CancellationToken, Task<string?>>? provider = null)
    {
        var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var facade = Client.Value.Connect(new Uri("http://backend.test/"), options =>
        {
            options.HttpMessageHandler = (Func<HttpMessageHandler>)(() => new SilentBackend(waitsFor, waiting));
            options.ConfigureAllHubs = (Action<IHubConnectionBuilder>)(builder =>
                builder.Services.Configure<HttpConnectionOptions>(o => o.Transports = HttpTransportType.LongPolling));
            if (waitsFor == "token")
            {
                provider = async ct =>
                {
                    waiting.TrySetResult();
                    await Task.Delay(Timeout.Infinite, ct);
                    return null;
                };
            }
            options.AccessTokenProvider = provider;
        });
        return (facade, waiting.Task);
    }

    /// <summary>Answers the negotiation, unless that is what the start waits for, and no other request.</summary>
    private sealed class SilentBackend(string waitsFor, TaskCompletionSource waiting) : HttpMessageHandler
    {
        private const string Negotiation = """
            {"negotiateVersion":1,"connectionId":"c","connectionToken":"t","availableTransports":[{"transport":"LongPolling","transferFormats":["Text"]}]}
            """;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (waitsFor != "negotiation" && request.RequestUri!.AbsolutePath.EndsWith("/negotiate", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Negotiation, Encoding.UTF8, "application/json") };

            waiting.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new InvalidOperationException("Not reached.");
        }
    }
}
