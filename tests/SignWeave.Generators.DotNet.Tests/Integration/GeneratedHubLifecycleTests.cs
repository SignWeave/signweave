using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// Runtime (behavioral) integration tests for the generated hub client's lifecycle —
/// the gate/disposal/restart races the emitter's <c>Assert.Contains</c> tests can't
/// exercise. Drives the REAL, freshly-generated <c>OrderTrackingHubClient</c> against a
/// real in-process <c>HubConnection</c>, with every race made deterministic through
/// controlled synchronization (a negotiate gate and a server-side hub-filter gate —
/// never <c>Thread.Sleep</c>).
/// </summary>
[Collection(AloneCollection.Name)]
public sealed class GeneratedHubLifecycleTests
    : IClassFixture<SampleBackendFactory>, IClassFixture<GeneratedDotNetClientFixture>
{
    private readonly SampleBackendFactory _factory;
    private readonly GeneratedDotNetClientFixture _generated;

    public GeneratedHubLifecycleTests(SampleBackendFactory factory, GeneratedDotNetClientFixture generated)
    {
        _factory = factory;
        _generated = generated;
    }

    // A fresh transport handler is handed to every connection start (SignalR disposes it
    // on stop), while the NegotiateGate state survives across a restart.
    private static HubConnection BuildConnection(TestServer server, NegotiateGate gate, StopGate? stopping = null)
        => new HubConnectionBuilder()
            .WithUrl(
                new Uri(server.BaseAddress, "hubs/order-tracking"),
                o =>
                {
                    o.HttpMessageHandlerFactory = _ => new NegotiateGatingHandler(
                        stopping is null ? server.CreateHandler() : new StopGatingHandler(server.CreateHandler(), stopping), gate);
                    // Pin a single transport: WebSockets can't reach the in-memory TestServer
                    // (no WebSocket factory), and letting the client fall back re-negotiates,
                    // which makes negotiate counting/gating non-deterministic. LongPolling runs
                    // every request (negotiate + data) through the shared handler.
                    o.Transports = HttpTransportType.LongPolling;
                })
            .AddJsonProtocol(o =>
            {
                o.PayloadSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
                o.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
            })
            .Build();

    // Scenario 1 — Concurrent first-use: N parallel InvokeAsync calls where the first to
    // reach EnsureStartedAsync triggers the (single) StartAsync; all others block on the
    // gate and then proceed. None may observe a half-started connection.
    [Fact(Timeout = 60_000)]
    public async Task ConcurrentFirstUse_AllCallersStartCleanlyThroughTheGate()
    {
        var server = _factory.Server;
        var gate = new NegotiateGate(NegotiateGate.NeverBlock);
        await using var connection = BuildConnection(server, gate);
        await using var client = _generated.NewClient(connection);

        const int callers = 24;
        var orderId = Guid.NewGuid().ToString();
        var startLine = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var calls = Enumerable.Range(0, callers).Select(_ => Task.Run(async () =>
        {
            await startLine.Task;                        // line everyone up...
            await client.SubscribeToOrderAsync(orderId); // ...then storm the gate at once
        })).ToArray();

        startLine.SetResult();

        // Every concurrent first-use caller completes without InvalidOperationException
        // ("connection not active" / double-start). A second StartAsync on the same
        // HubConnection would throw, so all-succeed proves the gate serialized the start.
        await Task.WhenAll(calls).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(HubConnectionState.Connected, client.State);
        Assert.Equal(1, gate.NegotiateCount); // exactly one StartAsync reached the wire
    }

    // Scenario 2 — DisposeAsync mid-flight: an in-flight InvokeAsync while DisposeAsync
    // runs in parallel. A caller arriving during the gate-drain is cleanly rejected with
    // ObjectDisposedException; the in-flight caller is observed at its await site (no hang,
    // no torn result); nothing escapes as an unobserved task exception.
    [Fact(Timeout = 60_000)]
    public async Task DisposeAsyncMidInvoke_RejectsCallersCleanly_NoUnhandledEscape()
    {
        var serverGate = new GatingHubFilter("SubscribeToOrder");
        // ConfigureTestServices runs AFTER the app's own registrations, so the filter is added.
        await using var factory = _factory.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
            s.Configure<HubOptions>(o => o.AddFilter(serverGate))));
        var server = factory.Server;

        var gate = new NegotiateGate(NegotiateGate.NeverBlock);
        var connection = BuildConnection(server, gate);
        var client = _generated.NewClient(connection);

        var unobserved = new List<Exception>();
        void OnUnobserved(object? _, UnobservedTaskExceptionEventArgs e)
        {
            lock (unobserved)
            {
                unobserved.Add(e.Exception);
            }

            e.SetObserved();
        }

        TaskScheduler.UnobservedTaskException += OnUnobserved;
        Exception? inFlightOutcome;
        try
        {
            await client.StartAsync();

            // A genuinely in-flight server call: SubscribeToOrder blocks inside the hub filter.
            var inFlight = client.SubscribeToOrderAsync(Guid.NewGuid().ToString());
            await serverGate.Entered.WaitAsync(TimeSpan.FromSeconds(15)); // confirm it is on the wire

            // Begin disposing. DisposeAsync sets its atomic _disposed guard synchronously
            // (before its first await), then drains the connect-gate.
            var dispose = client.DisposeAsync().AsTask();

            // A caller arriving during the dispose gate-drain must be rejected cleanly —
            // this is the gate-drain behavior the emitter's substring tests can't verify.
            var duringDispose = await Record.ExceptionAsync(
                () => client.SubscribeToOrderAsync(Guid.NewGuid().ToString()));
            Assert.IsType<ObjectDisposedException>(duringDispose);

            // Release the server so dispose can drain (avoids a mutual stop/hub-method wait),
            // then confirm the in-flight caller is observed — exception or result, never a hang.
            serverGate.Release();
            inFlightOutcome = await Record.ExceptionAsync(async () => await inFlight)
                .WaitAsync(TimeSpan.FromSeconds(20));
            await dispose.WaitAsync(TimeSpan.FromSeconds(20));
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= OnUnobserved;
        }

        // When the in-flight caller faulted, it was a clean teardown exception (observed at
        // the await site), not a stuck task or an arbitrary failure.
        if (inFlightOutcome is not null)
        {
            Assert.True(
                inFlightOutcome is ObjectDisposedException or OperationCanceledException
                    or InvalidOperationException or IOException or HubException,
                $"Unexpected exception from disposed mid-flight invoke: "
                + $"{inFlightOutcome.GetType().FullName}: {inFlightOutcome.Message}");
        }

        // Nothing leaked as an unobserved task exception from the await sites.
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        lock (unobserved)
        {
            Assert.Empty(unobserved);
        }
    }

    // Scenario 3 — RestartAsync race: a parallel InvokeAsync launched during a running
    // RestartAsync must never run against the torn connection. The restart holds the
    // connect-gate across Stop+Start, so the concurrent caller blocks until the restart
    // fully completes; the client is never observed Connected between the Stop and Start.
    [Fact(Timeout = 60_000)]
    public async Task InvokeDuringRestart_IsGatedUntilRestartCompletes_NoTornWindow()
    {
        var server = _factory.Server;
        // Block the SECOND negotiate — the START half of RestartAsync — to hold the torn
        // window (after Stop, before Start completes) open deterministically.
        var gate = new NegotiateGate(blockOrdinal: 2);
        await using var connection = BuildConnection(server, gate);
        await using var client = _generated.NewClient(connection);

        await client.StartAsync();
        Assert.Equal(HubConnectionState.Connected, client.State);

        var restart = client.RestartAsync();

        // Wait until restart has stopped the old connection and is blocked mid-Start.
        await gate.BlockedNegotiateEntered.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.NotEqual(HubConnectionState.Connected, client.State); // genuinely torn

        // A parallel invoke during the torn window must be held by the gate, not run
        // against a half-open connection.
        var duringRestart = client.SubscribeToOrderAsync(Guid.NewGuid().ToString());

        // Give it a chance to (wrongly) slip through; it must still be pending, and the
        // client must still not report Connected.
        var settled = await Task.WhenAny(duringRestart, Task.Delay(TimeSpan.FromMilliseconds(500)));
        Assert.NotSame(duringRestart, settled);
        Assert.NotEqual(HubConnectionState.Connected, client.State);

        gate.ReleaseBlockedNegotiate(); // let restart's Start complete

        await restart.WaitAsync(TimeSpan.FromSeconds(20));
        await duringRestart.WaitAsync(TimeSpan.FromSeconds(20)); // proceeds cleanly once reconnected
        Assert.Equal(HubConnectionState.Connected, client.State);
    }

    /// <summary>
    /// How long a disposal may take that has a start under way to end. It takes milliseconds; the
    /// limit is what a broken one costs, whose wait has no end while the negotiation is blocked.
    /// </summary>
    private static readonly TimeSpan DisposalLimit = TimeSpan.FromSeconds(10);

    // Scenario 4 — DisposeAsync during a start (#410): the server accepted the connection and does
    // not answer the negotiation. The disposal ends the start, whoever began it, and finishes. The
    // caller whose start was cut off and one that waits behind it at the gate get the same exception.
    [Theory(Timeout = 60_000)]
    [InlineData("StartAsync")]
    [InlineData("a first call")]
    [InlineData("RestartAsync")]
    public async Task DisposeAsyncDuringAStart_EndsTheStart(string startedBy)
    {
        var gate = new NegotiateGate(blockOrdinal: startedBy == "RestartAsync" ? 2 : 1);
        await using var connection = BuildConnection(_factory.Server, gate);
        var client = _generated.NewClient(connection);
        try
        {
            if (startedBy == "RestartAsync")
            {
                await client.StartAsync();
            }

            var starting = startedBy switch
            {
                "StartAsync" => client.StartAsync(),
                "RestartAsync" => client.RestartAsync(),
                _ => client.SubscribeToOrderAsync(Guid.NewGuid().ToString()),
            };
            await gate.BlockedNegotiateEntered.WaitAsync(TimeSpan.FromSeconds(15));
            var behindIt = client.SubscribeToOrderAsync(Guid.NewGuid().ToString());

            await client.DisposeAsync().AsTask().WaitAsync(DisposalLimit);

            var cutOff = await Assert.ThrowsAsync<ObjectDisposedException>(() => starting.WaitAsync(DisposalLimit));
            Assert.IsAssignableFrom<OperationCanceledException>(cutOff.InnerException);
            await Assert.ThrowsAsync<ObjectDisposedException>(() => behindIt.WaitAsync(DisposalLimit));
            Assert.Equal(HubConnectionState.Disconnected, client.State);
        }
        finally
        {
            gate.ReleaseBlockedNegotiate();
        }
    }

    // Scenario 5 — DisposeAsync while RestartAsync is still stopping the old connection (#410):
    // there is no start to end yet, and none may begin once the stop is over.
    [Fact(Timeout = 60_000)]
    public async Task DisposeAsyncWhileARestartStops_KeepsItFromStartingAgain()
    {
        var gate = new NegotiateGate(blockOrdinal: 2);
        var stopping = new StopGate();
        await using var connection = BuildConnection(_factory.Server, gate, stopping);
        var client = _generated.NewClient(connection);
        try
        {
            await client.StartAsync();
            var restart = client.RestartAsync();
            await stopping.Entered.WaitAsync(TimeSpan.FromSeconds(15));

            var dispose = client.DisposeAsync().AsTask();
            Assert.False(dispose.IsCompleted); // the stop of the restart is waited for
            stopping.Release();

            await dispose.WaitAsync(DisposalLimit);
            await Assert.ThrowsAsync<ObjectDisposedException>(() => restart.WaitAsync(DisposalLimit));
            Assert.Equal(1, gate.NegotiateCount); // the first start's; the restart sent none
            Assert.Equal(HubConnectionState.Disconnected, client.State);
        }
        finally
        {
            stopping.Release();
            gate.ReleaseBlockedNegotiate();
        }
    }

    // Scenario 6 — several disposals at once during a start, and one more afterwards (#410).
    [Fact(Timeout = 60_000)]
    public async Task ConcurrentDisposalsDuringAStart_AllFinish()
    {
        var gate = new NegotiateGate(blockOrdinal: 1);
        await using var connection = BuildConnection(_factory.Server, gate);
        var client = _generated.NewClient(connection);
        try
        {
            var starting = client.StartAsync();
            await gate.BlockedNegotiateEntered.WaitAsync(TimeSpan.FromSeconds(15));

            await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(async () => await client.DisposeAsync())))
                .WaitAsync(DisposalLimit);
            await client.DisposeAsync().AsTask().WaitAsync(DisposalLimit);

            await Assert.ThrowsAsync<ObjectDisposedException>(() => starting.WaitAsync(DisposalLimit));
            await Assert.ThrowsAsync<ObjectDisposedException>(() => client.StartAsync());
            await Assert.ThrowsAsync<ObjectDisposedException>(() => client.RestartAsync());
        }
        finally
        {
            gate.ReleaseBlockedNegotiate();
        }
    }

    // Scenario 7 — the caller's own token (#410): it ends the caller's start, the cancellation
    // names that token, and the client can start again.
    [Theory(Timeout = 60_000)]
    [InlineData("StartAsync")]
    [InlineData("a first call")]
    [InlineData("RestartAsync")]
    public async Task ACallersOwnToken_EndsItsStart_AndIsTheTokenOfTheCancellation(string startedBy)
    {
        var gate = new NegotiateGate(blockOrdinal: 1);
        await using var connection = BuildConnection(_factory.Server, gate);
        await using var client = _generated.NewClient(connection);
        using var cts = new CancellationTokenSource();
        var starting = startedBy switch
        {
            "StartAsync" => client.StartAsync(cts.Token),
            "RestartAsync" => client.RestartAsync(cts.Token),
            _ => client.SubscribeToOrderAsync(Guid.NewGuid().ToString(), cts.Token),
        };
        await gate.BlockedNegotiateEntered.WaitAsync(TimeSpan.FromSeconds(15));

        cts.Cancel();

        // A TaskCanceledException, as SignalR throws: code that catches that type goes on working.
        var cancelled = await Assert.ThrowsAsync<TaskCanceledException>(() => starting.WaitAsync(DisposalLimit));
        Assert.Equal(cts.Token, cancelled.CancellationToken);
        await client.StartAsync().WaitAsync(DisposalLimit);
        Assert.Equal(HubConnectionState.Connected, client.State);
    }

    // The premise of the guide on ending a client within a time limit (#411): SignalR does not look
    // at the token of StopAsync, so a token that expires is no limit.
    [Fact(Timeout = 60_000)]
    public async Task TheTokenOfStopAsync_IsNoLimit()
    {
        var stopping = new StopGate();
        await using var connection = BuildConnection(_factory.Server, new NegotiateGate(NegotiateGate.NeverBlock), stopping);
        await using var client = _generated.NewClient(connection);
        try
        {
            await client.StartAsync();
            using var cts = new CancellationTokenSource();
            var stop = client.StopAsync(cts.Token);
            await stopping.Entered.WaitAsync(TimeSpan.FromSeconds(15));

            cts.Cancel();

            Assert.NotSame(stop, await Task.WhenAny(stop, Task.Delay(TimeSpan.FromMilliseconds(300))));
            stopping.Release();
            await stop.WaitAsync(DisposalLimit); // no cancellation, although the token is cancelled
        }
        finally
        {
            stopping.Release();
        }
    }
}
