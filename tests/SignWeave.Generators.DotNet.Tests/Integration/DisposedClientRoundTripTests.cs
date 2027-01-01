using System.Diagnostics;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Http.Connections.Client;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #416: a disposed client refuses what is used for the first time afterwards, and every new REST
/// call, also one sent with an <see cref="HttpClient"/> of the caller. Whatever is created while
/// the disposal runs is disposed: <see cref="Created"/> counts the handlers and the connections
/// that a client was given or built, and those that were disposed.
/// </summary>
public sealed class DisposedClientRoundTripTests
{
    private const string Source = """
        using Microsoft.AspNetCore.Builder;
        using Microsoft.AspNetCore.Mvc;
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

        [ApiController, Route("api/tide")]
        public sealed class TideController : ControllerBase
        {
            [HttpGet]
            public string Get() => "ebb";
        }

        public interface IEvents { }

        public class LanternHub : Hub<IEvents>
        {
            public int Count() => 1;
            public async Task Burn() => await Task.Delay(Timeout.Infinite, Context.ConnectionAborted);
        }

        public class HarbourHub : Hub<IEvents> { public int Count() => 2; }
        """;

    private static readonly Lazy<InlineHubClient> Client = new(() => InlineHubClient.Generate(Source));

    /// <summary>What a broken disposal costs a test; one that works takes milliseconds.</summary>
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    // ---- a first use after the disposal ----

    [Theory(Timeout = 30_000)]
    [InlineData("Rest", false)]
    [InlineData("Rest", true)]
    [InlineData("Hubs", false)]
    public async Task A_First_Use_After_The_Disposal_Is_Refused_And_Creates_Nothing(string property, bool callersHttpClient)
    {
        await using var backend = await InlineBackend.HostAsync(Source);
        using var http = new HttpClient(backend.CreateHandler());
        var created = new Created();
        dynamic facade = Client.Value.Connect(backend.BaseAddress, o =>
        {
            created.Plug(o, backend);
            if (callersHttpClient)
                o.HttpClient = http;
        });

        await facade.DisposeAsync();

        var refused = Assert.Throws<ObjectDisposedException>((Action)(() => _ = property == "Rest" ? facade.Rest : facade.Hubs));
        Assert.Equal("Backend.Client.BackendClient", refused.ObjectName);
        Assert.Equal((0, 0), (created.Handlers, created.Connections));
    }

    [Fact(Timeout = 30_000)]
    public async Task A_Second_Hub_First_Used_After_The_Disposal_Is_Refused_And_Not_Built()
    {
        await using var backend = await InlineBackend.HostAsync(Source);
        var created = new Created();
        dynamic facade = Client.Value.Connect(backend.BaseAddress, o => created.Plug(o, backend));
        dynamic hubs = facade.Hubs;
        dynamic lantern = hubs.Lantern;
        Assert.Equal(1, await lantern.CountAsync(CancellationToken.None));

        await facade.DisposeAsync();

        Assert.Throws<ObjectDisposedException>((Action)(() => _ = hubs.Harbour));
        Assert.Throws<ObjectDisposedException>((Action)(() => _ = facade.Hubs.Harbour));
        // What was used before is still there to ask for its state, and refuses its calls.
        Assert.Equal(HubConnectionState.Disconnected, (HubConnectionState)facade.Hubs.Lantern.State);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => (Task)lantern.CountAsync(CancellationToken.None));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => (Task)lantern.StartAsync(CancellationToken.None));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => (Task)lantern.StopAsync(CancellationToken.None));
        // A display of the connection's state, which these three are for, is not refused either.
        ((IDisposable)lantern.OnClosed((Func<Exception?, Task>)(_ => Task.CompletedTask))).Dispose();
        ((IDisposable)lantern.OnReconnecting((Func<Exception?, Task>)(_ => Task.CompletedTask))).Dispose();
        ((IDisposable)lantern.OnReconnected((Func<string?, Task>)(_ => Task.CompletedTask))).Dispose();
        Assert.Equal(1, created.Connections);
        created.AssertAllDisposed();
    }

    /// <summary>
    /// What the reference says of a call of a hub method that is on its way: SignalR ends it with
    /// the connection, and as a cancellation, though its caller cancelled nothing.
    /// </summary>
    [Fact(Timeout = 30_000)]
    public async Task A_Hub_Call_On_Its_Way_Is_Cancelled()
    {
        await using var backend = await InlineBackend.HostAsync(Source);
        var created = new Created();
        dynamic facade = Client.Value.Connect(backend.BaseAddress, o => created.Plug(o, backend));
        Assert.Equal(1, await facade.Hubs.Lantern.CountAsync(CancellationToken.None));
        Task call = facade.Hubs.Lantern.BurnAsync(CancellationToken.None);
        Assert.False(call.IsCompleted);

        await ((ValueTask)facade.DisposeAsync()).AsTask().WaitAsync(Limit);

        await Assert.ThrowsAsync<TaskCanceledException>(() => call.WaitAsync(Limit));
        created.AssertAllDisposed();
    }

    // ---- REST calls ----

    [Theory(Timeout = 30_000)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_New_Rest_Call_After_The_Disposal_Is_Refused_And_Not_Sent(bool callersHttpClient)
    {
        await using var backend = await InlineBackend.HostAsync(Source);
        var requests = new Requests(backend.CreateHandler());
        using var http = new HttpClient(requests);
        var asked = 0;
        dynamic facade = Client.Value.Connect(backend.BaseAddress, o =>
        {
            o.AccessTokenProvider = (Func<CancellationToken, Task<string?>>)(_ =>
            {
                asked++;
                return Task.FromResult<string?>("t");
            });
            if (callersHttpClient)
                o.HttpClient = http;
            else
                o.HttpMessageHandler = (Func<HttpMessageHandler>)(() => requests);
        });
        dynamic tide = facade.Rest.Tide; // taken from the façade and kept
        Assert.Equal("ebb", (await tide.GetAsync(CancellationToken.None)).EnsureSuccess());

        await facade.DisposeAsync();

        var refused = await Assert.ThrowsAsync<ObjectDisposedException>(() => (Task)tide.GetAsync(CancellationToken.None));
        Assert.Equal("Backend.Client.BackendClient", refused.ObjectName);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => (Task)facade.Rest.Tide.GetAsync(CancellationToken.None));
        Assert.Equal((1, 1), (requests.Count, asked));
        Assert.Equal("/api/tide", ((Uri)tide.GetUrl()).AbsolutePath); // sends nothing

        // The caller's HttpClient is not disposed and works for its other users (#89): the ones who
        // send with it themselves, and REST clients without a façade.
        Assert.Equal(!callersHttpClient, requests.Disposed);
        if (callersHttpClient)
        {
            Assert.Equal("ebb", await http.GetStringAsync(new Uri(backend.BaseAddress, "api/tide")));
            using var based = new HttpClient(requests, disposeHandler: false) { BaseAddress = backend.BaseAddress };
            dynamic alone = Activator.CreateInstance(Client.Value.Type("BackendRestClients"), based, new System.Text.Json.JsonSerializerOptions())!;
            Assert.Equal("ebb", (await alone.Tide.GetAsync(CancellationToken.None)).EnsureSuccess());
        }
    }

    /// <summary>What the reference says of a call that is on its way when the disposal begins, wherever it waits.</summary>
    [Theory(Timeout = 30_000)]
    [InlineData("answer", true)]
    [InlineData("token", true)]
    [InlineData("answer", false)]
    [InlineData("token", false)]
    public async Task A_Rest_Call_On_Its_Way_Runs_To_Its_End_With_The_Callers_HttpClient_Only(string waitsFor, bool callersHttpClient)
    {
        await using var backend = await InlineBackend.HostAsync(Source);
        var gate = new Gate();
        var requests = new Requests(backend.CreateHandler(), waitsFor == "answer" ? gate : null);
        using var http = new HttpClient(requests);
        dynamic facade = Client.Value.Connect(backend.BaseAddress, o =>
        {
            if (callersHttpClient)
                o.HttpClient = http;
            else
                o.HttpMessageHandler = (Func<HttpMessageHandler>)(() => requests);
            if (waitsFor == "token")
            {
                o.AccessTokenProvider = (Func<CancellationToken, Task<string?>>)(async ct =>
                {
                    await gate.PassAsync(ct);
                    return "t";
                });
            }
        });
        Task call = facade.Rest.Tide.GetAsync(CancellationToken.None);
        await gate.Entered.WaitAsync(Limit);

        await ((ValueTask)facade.DisposeAsync()).AsTask().WaitAsync(Limit);

        if (callersHttpClient)
        {
            Assert.False(call.IsCompleted);
            gate.Open();
            await call.WaitAsync(Limit);
            Assert.Equal("ebb", ((dynamic)call).Result.EnsureSuccess());
        }
        else if (waitsFor == "answer")
        {
            await Assert.ThrowsAsync<TaskCanceledException>(() => call.WaitAsync(Limit));
        }
        else
        {
            gate.Open();
            await Assert.ThrowsAsync<ObjectDisposedException>(() => call.WaitAsync(Limit));
        }
    }

    // ---- an access at the same time as the disposal ----

    /// <summary>
    /// The disposal runs from its beginning to its end while a callback of the options is held, and
    /// with it the creation of what the caller asked for: the disposal does not wait for it, and
    /// what the creation still builds is disposed.
    /// </summary>
    [Theory(Timeout = 30_000)]
    [InlineData("ConfigureHttpClient")]
    [InlineData("HttpMessageHandler")]
    [InlineData("ConfigureJson")]
    [InlineData("Configure")]
    [InlineData("ConfigureAllHubs")]
    public async Task What_Is_Being_Created_When_The_Client_Is_Disposed_Does_Not_Stay_Behind(string callback)
    {
        await using var backend = await InlineBackend.HostAsync(Source);
        var created = new Created();
        var gate = new Gate();
        dynamic facade = Client.Value.Connect(backend.BaseAddress, o => created.Plug((object)o, backend, callback, () => gate.Pass()));
        var access = Task.Run(() => (Task)UseAsync(facade, callback));
        await gate.Entered.WaitAsync(Limit);

        await ((ValueTask)facade.DisposeAsync()).AsTask().WaitAsync(Limit);
        gate.Open();

        await Assert.ThrowsAsync<ObjectDisposedException>(() => access.WaitAsync(Limit));
        Assert.Equal(1, created.Handlers + created.Connections);
        created.AssertAllDisposed();
    }

    /// <summary>A callback of the options that disposes the client and waits for it, on its own thread or on another.</summary>
    [Theory(Timeout = 30_000)]
    [InlineData("ConfigureHttpClient", false)]
    [InlineData("ConfigureHttpClient", true)]
    [InlineData("HttpMessageHandler", false)]
    [InlineData("HttpMessageHandler", true)]
    [InlineData("ConfigureJson", false)]
    [InlineData("ConfigureJson", true)]
    [InlineData("Configure", false)]
    [InlineData("Configure", true)]
    [InlineData("ConfigureAllHubs", false)]
    [InlineData("ConfigureAllHubs", true)]
    public async Task A_Callback_Of_The_Options_May_Dispose_The_Client(string callback, bool onAnotherThread)
    {
        await using var backend = await InlineBackend.HostAsync(Source);
        var created = new Created();
        dynamic facade = null!;
        void Dispose() => ((ValueTask)facade.DisposeAsync()).AsTask().GetAwaiter().GetResult();
        facade = Client.Value.Connect(backend.BaseAddress, o => created.Plug((object)o, backend, callback, () =>
        {
            if (onAnotherThread)
                Task.Run(Dispose).GetAwaiter().GetResult();
            else
                Dispose();
        }));

        await Assert.ThrowsAsync<ObjectDisposedException>(() => Task.Run(() => (Task)UseAsync(facade, callback)).WaitAsync(Limit));

        Assert.Equal(1, created.Handlers + created.Connections);
        created.AssertAllDisposed();
    }

    /// <summary>
    /// The façade's <c>HttpClient</c> is the disposal's before <c>ConfigureHttpClient</c> runs, so one
    /// that fails there is disposed too. The first use keeps its own exception, also afterwards.
    /// </summary>
    [Fact(Timeout = 30_000)]
    public async Task An_HttpClient_Whose_Configuration_Fails_Is_Disposed_With_The_Client()
    {
        await using var backend = await InlineBackend.HostAsync(Source);
        var created = new Created();
        dynamic facade = Client.Value.Connect(backend.BaseAddress, o => created.Plug((object)o, backend, "ConfigureHttpClient", () => throw new InvalidOperationException("the callback")));
        Assert.Equal("the callback", Assert.Throws<InvalidOperationException>((Action)(() => _ = facade.Rest)).Message);
        Assert.Equal(1, created.Handlers);

        await facade.DisposeAsync();

        created.AssertAllDisposed();
        Assert.Equal("the callback", Assert.Throws<InvalidOperationException>((Action)(() => _ = facade.Rest)).Message);
    }

    /// <summary>A hub is configured with what the client has besides it: nothing is locked meanwhile, not for another thread either.</summary>
    [Theory(Timeout = 30_000)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_Callback_Of_The_Options_May_Use_The_Client(bool onAnotherThread)
    {
        await using var backend = await InlineBackend.HostAsync(Source);
        var created = new Created();
        dynamic facade = null!;
        var seen = "";
        void Use()
        {
            string tide = facade.Rest.Tide.GetAsync(CancellationToken.None).GetAwaiter().GetResult().EnsureSuccess();
            int harbour = facade.Hubs.Harbour.CountAsync(CancellationToken.None).GetAwaiter().GetResult();
            seen = $"{tide} {harbour}";
        }
        facade = Client.Value.Connect(backend.BaseAddress, o => created.Plug((object)o, backend, "Configure", () =>
        {
            if (onAnotherThread)
                Task.Run(Use).GetAwaiter().GetResult();
            else
                Use();
        }));

        Task<int> count = await Task.Run(() => Task.FromResult((Task<int>)facade.Hubs.Lantern.CountAsync(CancellationToken.None))).WaitAsync(Limit);

        Assert.Equal(1, await count.WaitAsync(Limit));
        Assert.Equal("ebb 2", seen);
        await facade.DisposeAsync();
        created.AssertAllDisposed();
    }

    /// <summary>
    /// First uses of REST and of two hubs while the client is disposed, many times over: each is
    /// refused or works, and nothing that was created is left.
    /// </summary>
    [Fact(Timeout = 120_000)]
    public async Task First_Uses_During_The_Disposal_Leave_No_Connection_And_No_Handler()
    {
        await using var backend = await InlineBackend.HostAsync(Source);
        _ = Client.Value;
        var refused = 0;
        var worked = 0;
        for (var round = 0; round < 300; round++)
        {
            var created = new Created();
            dynamic facade = Client.Value.Connect(backend.BaseAddress, o => created.Plug(o, backend));
            using var line = new Barrier(4);
            // On threads of their own: the four wait for each other, and a pool that other tests keep
            // busy may need seconds for each thread it adds.
            Task Race(TimeSpan later, Func<Task> use) => Task.Factory.StartNew(async () =>
            {
                line.SignalAndWait();
                var since = Stopwatch.GetTimestamp();
                while (Stopwatch.GetElapsedTime(since) < later)
                    Thread.SpinWait(10);
                try
                {
                    await use();
                    Interlocked.Increment(ref worked);
                }
                catch (Exception e) when (e is ObjectDisposedException or OperationCanceledException)
                {
                    Interlocked.Increment(ref refused);
                }
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap();

            // From one round to the next the disposal comes later, by microseconds at first, up to
            // some milliseconds, when what was used first is created and a connection is starting.
            var step = round % 60;
            await Task.WhenAll(
                Race(TimeSpan.Zero, () => facade.Rest.Tide.GetAsync(CancellationToken.None)),
                Race(TimeSpan.Zero, () => facade.Hubs.Lantern.StartAsync(CancellationToken.None)),
                Race(TimeSpan.Zero, () => facade.Hubs.Harbour.StartAsync(CancellationToken.None)),
                Race(TimeSpan.FromMicroseconds(step * step * 2), () => ((ValueTask)facade.DisposeAsync()).AsTask())).WaitAsync(TimeSpan.FromSeconds(30));

            created.AssertAllDisposed();
        }

        Assert.True(refused > 0 && worked > 300, $"{refused} refused, {worked} worked"); // 300 are the disposals
    }

    // ---- a second disposal ----

    [Fact(Timeout = 30_000)]
    public async Task A_Second_Disposal_During_The_First_Has_No_Effect_And_Does_Not_Wait()
    {
        await using var backend = await InlineBackend.HostAsync(Source);
        var stopping = new StopGate();
        var answer = new Gate();
        dynamic facade = Client.Value.Connect(backend.BaseAddress, o =>
        {
            // The end of the connection is held, and the answer to the REST call.
            o.HttpMessageHandler = (Func<HttpMessageHandler>)(() => new StopGatingHandler(
                new Requests(backend.CreateHandler(), r => r.RequestUri!.AbsolutePath == "/api/tide" ? answer : null), stopping));
            o.ConfigureAllHubs = LongPolling;
        });
        await facade.Hubs.Lantern.StartAsync(CancellationToken.None);
        Task call = facade.Rest.Tide.GetAsync(CancellationToken.None);
        await answer.Entered.WaitAsync(Limit);

        Task first = ((ValueTask)facade.DisposeAsync()).AsTask();
        await stopping.Entered.WaitAsync(Limit);
        ValueTask second = facade.DisposeAsync();

        Assert.True(second.IsCompletedSuccessfully);
        Assert.False(first.IsCompleted);
        // The first disposes the façade's HttpClient once the connections are stopped; the second did not.
        answer.Open();
        await call.WaitAsync(Limit);
        Assert.Equal("ebb", ((dynamic)call).Result.EnsureSuccess());
        stopping.Release();
        await first.WaitAsync(Limit);
        await ((ValueTask)facade.DisposeAsync()).AsTask().WaitAsync(Limit);
    }

    /// <summary>The façade does not wait for a disposal of its hubs that somebody else began, nor end what that one has not reached.</summary>
    [Fact(Timeout = 30_000)]
    public async Task The_Disposal_Of_The_Facade_Does_Not_Wait_For_One_Of_Its_Hubs()
    {
        await using var backend = await InlineBackend.HostAsync(Source);
        var stopping = new StopGate();
        dynamic facade = Client.Value.Connect(backend.BaseAddress, o =>
        {
            o.HttpMessageHandler = (Func<HttpMessageHandler>)(() => new StopGatingHandler(backend.CreateHandler(), stopping));
            o.ConfigureAllHubs = LongPolling;
        });
        await facade.Hubs.Lantern.StartAsync(CancellationToken.None);
        await facade.Hubs.Harbour.StartAsync(CancellationToken.None);

        Task hubs = ((ValueTask)facade.Hubs.DisposeAsync()).AsTask();
        await stopping.Entered.WaitAsync(Limit);
        await ((ValueTask)facade.DisposeAsync()).AsTask().WaitAsync(Limit);

        Assert.False(hubs.IsCompleted);
        Assert.Equal(HubConnectionState.Connected, (HubConnectionState)facade.Hubs.Harbour.State);
        Assert.Throws<ObjectDisposedException>((Action)(() => _ = facade.Rest));
        stopping.Release();
        await hubs.WaitAsync(Limit);
        Assert.Equal(HubConnectionState.Disconnected, (HubConnectionState)facade.Hubs.Harbour.State);
    }

    // ---- the hub clients without the façade ----

    [Fact(Timeout = 30_000)]
    public async Task The_Hub_Clients_Alone_Refuse_A_First_Use_After_Their_Disposal()
    {
        await using var backend = await InlineBackend.HostAsync(Source);
        var created = new Created();
        dynamic hubs = Activator.CreateInstance(Client.Value.Type("BackendHubClients"), Client.Value.Options(backend.BaseAddress, o => created.Plug(o, backend)))!;
        Assert.Equal(1, await hubs.Lantern.CountAsync(CancellationToken.None));

        await hubs.DisposeAsync();
        await hubs.DisposeAsync();

        var refused = Assert.Throws<ObjectDisposedException>((Action)(() => _ = hubs.Harbour));
        Assert.Equal("Backend.Client.BackendHubClients", refused.ObjectName);
        Assert.Equal(1, created.Connections);
        created.AssertAllDisposed();
    }

    /// <summary><c>client.Hubs.DisposeAsync()</c> ends the hubs of the façade, not its REST clients.</summary>
    [Fact(Timeout = 30_000)]
    public async Task Disposing_The_Hubs_Of_A_Facade_Leaves_Its_Rest_Clients()
    {
        await using var backend = await InlineBackend.HostAsync(Source);
        var created = new Created();
        dynamic facade = Client.Value.Connect(backend.BaseAddress, o => created.Plug(o, backend));

        await facade.Hubs.DisposeAsync();

        Assert.Throws<ObjectDisposedException>((Action)(() => _ = facade.Hubs.Lantern));
        Assert.Equal("ebb", (await facade.Rest.Tide.GetAsync(CancellationToken.None)).EnsureSuccess());
        await facade.DisposeAsync();
        created.AssertAllDisposed();
    }

    // ---- dependency injection ----

    /// <summary>
    /// The container disposes the façade once for each of its two registrations, and a scope not at
    /// all: the façade is a singleton.
    /// </summary>
    [Fact(Timeout = 30_000)]
    public async Task A_Scope_Leaves_The_Client_In_Use_And_The_Container_Disposes_It()
    {
        await using var backend = await InlineBackend.HostAsync(Source);
        var created = new Created();
        var services = new ServiceCollection();
        Client.Value.Type("BackendClientServiceCollectionExtensions").GetMethod("AddBackendClient")!.Invoke(null, [services, Client.Value.Configure(o =>
        {
            o.BaseAddress = backend.BaseAddress;
            created.Plug(o, backend);
        })]);
        var provider = services.BuildServiceProvider(validateScopes: true);
        dynamic facade;
        await using (var scope = provider.CreateAsyncScope())
        {
            facade = scope.ServiceProvider.GetRequiredService(Client.Value.Type("IBackendClient"));
            Assert.Same((object)facade, scope.ServiceProvider.GetRequiredService(Client.Value.Type("BackendClient")));
            Assert.Equal(1, await facade.Hubs.Lantern.CountAsync(CancellationToken.None));
        }

        // First uses after the scope, and the hub that was used in it.
        Assert.Equal("ebb", (await facade.Rest.Tide.GetAsync(CancellationToken.None)).EnsureSuccess());
        Assert.Equal(HubConnectionState.Connected, (HubConnectionState)facade.Hubs.Lantern.State);

        await provider.DisposeAsync();

        Assert.Throws<ObjectDisposedException>((Action)(() => _ = facade.Hubs.Harbour));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => (Task)facade.Rest.Tide.GetAsync(CancellationToken.None));
        created.AssertAllDisposed();
    }

    // ---- helpers ----

    /// <summary>A hub connection on a test server: it has no WebSockets.</summary>
    private static readonly Action<IHubConnectionBuilder> LongPolling =
        b => b.Services.Configure<HttpConnectionOptions>(c => c.Transports = HttpTransportType.LongPolling);

    /// <summary>The first use that leads to the callback: of REST, or of a hub.</summary>
    private static Task UseAsync(dynamic facade, string callback)
        => callback is "Configure" or "ConfigureAllHubs"
            ? facade.Hubs.Lantern.StartAsync(CancellationToken.None)
            : facade.Rest.Tide.GetAsync(CancellationToken.None);

    /// <summary>Holds whoever passes until it is opened.</summary>
    private sealed class Gate
    {
        private readonly TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _open = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Entered => _entered.Task;

        public void Open() => _open.TrySetResult();

        public Task PassAsync(CancellationToken ct)
        {
            _entered.TrySetResult();
            return _open.Task.WaitAsync(ct);
        }

        /// <summary>For a callback of the options, which cannot await.</summary>
        public void Pass() => PassAsync(CancellationToken.None).WaitAsync(Limit).GetAwaiter().GetResult();
    }

    /// <summary>Counts the requests, and holds the ones that have a gate.</summary>
    private sealed class Requests(HttpMessageHandler inner, Func<HttpRequestMessage, Gate?> gateOf) : DelegatingHandler(inner)
    {
        public Requests(HttpMessageHandler inner, Gate? gate = null) : this(inner, _ => gate) { }

        public int Count;
        public bool Disposed;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Count);
            if (gateOf(request) is { } gate)
                await gate.PassAsync(cancellationToken);
            return await base.SendAsync(request, cancellationToken);
        }

        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }
    }

    /// <summary>
    /// The handlers a client asked for and the connections it built. A connection makes a logger
    /// provider of its own when it is built, and disposes it when it is disposed, started or not.
    /// </summary>
    private sealed class Created
    {
        private int _handlers;
        private int _connections;
        private int _disposedHandlers;
        private int _disposedConnections;

        public int Handlers => Volatile.Read(ref _handlers);

        public int Connections => Volatile.Read(ref _connections);

        /// <summary>Sets the options so that everything is counted; <paramref name="then"/> runs inside one of the callbacks.</summary>
        public void Plug(object target, InlineBackend backend, string? callback = null, Action? then = null)
        {
            dynamic options = target;
            void At(string name)
            {
                if (name == callback)
                    then!();
            }
            options.ConfigureHttpClient = (Action<HttpClient>)(_ => At("ConfigureHttpClient"));
            options.ConfigureJson = (Action<System.Text.Json.JsonSerializerOptions>)(_ => At("ConfigureJson"));
            options.HttpMessageHandler = (Func<HttpMessageHandler>)(() =>
            {
                var handler = new Tracked(this, backend.CreateHandler());
                At("HttpMessageHandler");
                return handler;
            });
            options.LanternHub.Configure = (Action<IHubConnectionBuilder>)(_ => At("Configure"));
            options.ConfigureAllHubs = (Action<IHubConnectionBuilder>)(b =>
            {
                LongPolling(b);
                b.Services.AddSingleton<ILoggerProvider>(_ => new Marker(this));
                At("ConfigureAllHubs");
            });
        }

        public void AssertAllDisposed()
            => Assert.Equal((Handlers, Connections), (Volatile.Read(ref _disposedHandlers), Volatile.Read(ref _disposedConnections)));

        private sealed class Tracked : DelegatingHandler
        {
            private readonly Created _created;
            private int _disposed;

            public Tracked(Created created, HttpMessageHandler inner) : base(inner)
            {
                _created = created;
                Interlocked.Increment(ref created._handlers);
            }

            protected override void Dispose(bool disposing)
            {
                if (Interlocked.Exchange(ref _disposed, 1) == 0)
                    Interlocked.Increment(ref _created._disposedHandlers);
                base.Dispose(disposing);
            }
        }

        private sealed class Marker : ILoggerProvider
        {
            private readonly Created _created;
            private int _disposed;

            public Marker(Created created)
            {
                _created = created;
                Interlocked.Increment(ref created._connections);
            }

            public ILogger CreateLogger(string categoryName) => NullLogger.Instance;

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _disposed, 1) == 0)
                    Interlocked.Increment(ref _created._disposedConnections);
            }
        }
    }
}
