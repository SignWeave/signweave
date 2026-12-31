using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using SampleBackend.Tracking;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// Boots the SampleBackend in-memory — the same harness shape the SampleBackend.Tests
/// end-to-end tests use (<see cref="WebApplicationFactory{T}"/> + <c>server.CreateHandler()</c>
/// for a real, in-process <c>HubConnection</c>) — with the order-lifecycle simulator
/// neutralised so it can't push events mid-test.
/// </summary>
public sealed class SampleBackendFactory : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.ConfigureServices(services =>
        {
            services.RemoveAll<IHostedService>();
            services.RemoveAll<IOrderLifecycleScheduler>();
            services.AddSingleton<IOrderLifecycleScheduler, NoOpScheduler>();
        });
    }

    private sealed class NoOpScheduler : IOrderLifecycleScheduler
    {
        public void Track(Guid orderId)
        {
            // intentionally empty — no lifecycle progression during lifecycle tests
        }
    }
}

/// <summary>
/// Shared, connection-independent negotiate state: counts negotiate requests and can
/// block a chosen one (by ordinal) so the START half of a <c>RestartAsync</c> is paused
/// deterministically without touching the server pipeline. It lives outside the
/// per-connection <see cref="NegotiateGatingHandler"/> because SignalR disposes the
/// message handler each time a connection stops, but the gate must survive a restart.
/// </summary>
internal sealed class NegotiateGate
{
    public const int NeverBlock = int.MaxValue;

    private readonly int _blockOrdinal;
    private readonly TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _count;

    public NegotiateGate(int blockOrdinal) => _blockOrdinal = blockOrdinal;

    /// <summary>Completes once the gated negotiate request has arrived and is blocked.</summary>
    public Task BlockedNegotiateEntered => _entered.Task;

    public int NegotiateCount => Volatile.Read(ref _count);

    public void ReleaseBlockedNegotiate() => _release.TrySetResult();

    public async Task OnNegotiateAsync(CancellationToken ct)
    {
        var ordinal = Interlocked.Increment(ref _count);
        if (ordinal != _blockOrdinal)
        {
            return;
        }

        _entered.TrySetResult();
        await using var reg = ct.Register(() => _release.TrySetCanceled(ct));
        await _release.Task.ConfigureAwait(false);
    }
}

/// <summary>
/// Blocks the request that ends a long-polling connection (DELETE) until released, and so the
/// stop of the connection: the first half of a <c>RestartAsync</c> is held open.
/// </summary>
internal sealed class DeleteGate
{
    private readonly TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Completes once the DELETE request has arrived and is blocked.</summary>
    public Task Entered => _entered.Task;

    public void Release() => _release.TrySetResult();

    public Task OnDeleteAsync()
    {
        _entered.TrySetResult();
        return _release.Task;
    }
}

/// <summary>
/// Per-connection client-side transport shim over the in-memory TestServer handler that
/// routes negotiate requests through a shared <see cref="NegotiateGate"/>, and the request
/// that ends the connection through a <see cref="DeleteGate"/> where one is given. A fresh
/// instance is handed to every connection start (SignalR disposes it on stop).
/// </summary>
internal sealed class NegotiateGatingHandler : DelegatingHandler
{
    private readonly NegotiateGate _gate;
    private readonly DeleteGate? _stopping;

    public NegotiateGatingHandler(HttpMessageHandler inner, NegotiateGate gate, DeleteGate? stopping = null)
        : base(inner)
    {
        _gate = gate;
        _stopping = stopping;
    }

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.RequestUri is not null
            && request.RequestUri.AbsolutePath.EndsWith("/negotiate", StringComparison.Ordinal))
        {
            await _gate.OnNegotiateAsync(cancellationToken).ConfigureAwait(false);
        }

        if (request.Method == HttpMethod.Delete && _stopping is not null)
        {
            await _stopping.OnDeleteAsync().ConfigureAwait(false);
        }

        return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>
/// Server-side gate: a hub filter that blocks the chosen hub method until released,
/// keeping a client <c>InvokeAsync</c> genuinely in-flight while the test races
/// <c>DisposeAsync</c> against it. Gating via a filter keeps the real hub in play and
/// works against a method whose wire arity the generated client actually matches
/// (SubscribeToOrder — one argument, no injected CancellationToken).
/// </summary>
internal sealed class GatingHubFilter : IHubFilter
{
    private readonly string _method;
    private readonly TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public GatingHubFilter(string gatedMethodName) => _method = gatedMethodName;

    /// <summary>Completes once the server has entered the gated method and is blocked.</summary>
    public Task Entered => _entered.Task;

    public void Release() => _release.TrySetResult();

    public async ValueTask<object?> InvokeMethodAsync(
        HubInvocationContext invocationContext, Func<HubInvocationContext, ValueTask<object?>> next)
    {
        if (string.Equals(invocationContext.HubMethodName, _method, StringComparison.Ordinal))
        {
            _entered.TrySetResult();
            var aborted = invocationContext.Context.ConnectionAborted;
            await using var reg = aborted.Register(() => _release.TrySetCanceled(aborted));
            await _release.Task.ConfigureAwait(false);
        }

        return await next(invocationContext).ConfigureAwait(false);
    }
}
