using System.Diagnostics;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;
using SampleBackend.Tests.Tracking;
using SampleBackend.Tracking;
using Xunit;

namespace SampleBackend.Tests;

public class ApiFactoryFixture : WebApplicationFactory<Program>, IAsyncLifetime
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.ConfigureServices(services =>
        {
            // Stop the simulator's BackgroundService timer and swap the scheduler action
            // surface for a no-op, so endpoint tests don't trigger lifecycle progression.
            // The simulator singleton itself stays registered because IOrderTrackingQuery
            // depends on it directly for snapshot reads (returns empty state when no orders
            // are tracked, which is what endpoint tests expect).
            services.RemoveAll<Microsoft.Extensions.Hosting.IHostedService>();
            services.RemoveAll<IOrderLifecycleScheduler>();

            services.AddSingleton<IOrderLifecycleScheduler, NoOpLifecycleScheduler>();
        });
    }

    /// <summary>
    /// Starts the host before the first test of the class. Started lazily it counts against
    /// that test's timeout, and on a busy CI runner a host start has taken longer than that.
    /// </summary>
    Task IAsyncLifetime.InitializeAsync()
    {
        _ = Server;
        return Task.CompletedTask;
    }

    async Task IAsyncLifetime.DisposeAsync() => await DisposeAsync();

    /// <summary>
    /// A connection to the order-tracking hub that stays inside the in-memory server.
    /// </summary>
    /// <remarks>
    /// The transport is pinned to long polling, which sends every request through the test
    /// server's handler. Left to choose, the client tries WebSockets first, and that request
    /// bypasses the handler: it goes to whatever listens on port 80 of the machine. On the
    /// Windows CI runner that is IIS, whose worker process starts with the first request. That
    /// takes seconds on an idle runner and longer than a test's timeout on a busy one (#114).
    /// </remarks>
    public HubConnection CreateHubConnection(Action<IHubConnectionBuilder>? configure = null)
    {
        var server = Server;
        var builder = new HubConnectionBuilder().WithUrl(
            new Uri(server.BaseAddress, "hubs/order-tracking"),
            o =>
            {
                o.HttpMessageHandlerFactory = _ => server.CreateHandler();
                o.Transports = HttpTransportType.LongPolling;
            });
        configure?.Invoke(builder);
        return builder.Build();
    }
}

/// <summary>
/// The backend with its real order-lifecycle simulator, on a clock the tests control.
/// </summary>
public sealed class LiveSimulatorApiFactoryFixture : ApiFactoryFixture
{
    /// <summary>
    /// The backend's clock. Time passes only when a test advances it, so an order moves on
    /// when the test says so: never before the test has subscribed, and without waiting.
    /// </summary>
    public FakeTimeProvider Clock { get; } = new(new DateTimeOffset(2026, 04, 18, 10, 0, 0, TimeSpan.Zero));

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        // No call to the base class, which would replace the simulator with a no-op.
        builder.ConfigureServices(services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(Clock);
        });
    }

    /// <summary>
    /// Advances the clock second by second until <paramref name="task"/> completes. The
    /// simulator arms its timer a moment after an order was placed, so one jump could come
    /// before there is a timer to fire.
    /// </summary>
    public async Task<T> AdvanceClockUntilAsync<T>(Task<T> task, TimeSpan timeout)
    {
        var waited = Stopwatch.StartNew();
        while (!task.IsCompleted)
        {
            if (waited.Elapsed > timeout)
                throw new TimeoutException($"Not completed after {timeout.TotalSeconds:0} s, with the clock advanced to {Clock.GetUtcNow():O}.");

            Clock.Advance(TimeSpan.FromSeconds(1));
            await Task.Delay(TimeSpan.FromMilliseconds(20));
        }
        return await task;
    }
}
