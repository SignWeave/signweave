using System.Reflection;
using Microsoft.AspNetCore.SignalR.Client;
using SignWeave.Generators.DotNet.Tests.Fixtures;
using SignWeave.Roslyn.Extraction;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// Compiles the .NET hub client emitted by the CURRENT generator (the checked-in
/// sample clients are point-in-time snapshots and can lag the emitter — they do
/// today: they carry no lifecycle wrapper), loads it into the test process, and
/// hands out live wrappers around a real <see cref="HubConnection"/>.
/// Built once per test class via <c>IClassFixture</c>.
/// </summary>
public sealed class GeneratedDotNetClientFixture
{
    private readonly Type _hubClientType;

    public GeneratedDotNetClientFixture()
    {
        var assembly = CompileGeneratedClient();
        _hubClientType = assembly.GetTypes()
            .Single(t => t is { IsClass: true, Name: "OrderTrackingHubClient" });
    }

    /// <summary>Wrap a live connection in the freshly-generated OrderTrackingHubClient.</summary>
    public GeneratedOrderTrackingClient NewClient(HubConnection connection)
        => new(_hubClientType, connection);

    private static Assembly CompileGeneratedClient()
    {
        // 1. Extract the IR from SampleBackend and generate the .NET client in-process.
        var compilation = SampleBackendCompilation.Build();
        var extraction = SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "SampleBackend",
            Target = "dotnet",
        });

        var files = DotNetGenerator.Generate(extraction.Model, new GeneratorOptions
        {
            GeneratorVersion = "0.1.0-test",
            RootNamespace = "SampleBackend.Client",
            EmitBanner = false,
        });

        // 2. Compile every emitted C# file against the live runtime + SignalR client
        //    assemblies, so the generated OrderTrackingHubClient(HubConnection) ctor binds
        //    to the exact HubConnection type the test constructs at runtime.
        return GeneratedCodeCompiler.CompileWholeClient(files);
    }
}

/// <summary>
/// Thin <c>dynamic</c> driver over the compiled generated <c>OrderTrackingHubClient</c>.
/// Lets the tests exercise the REAL generated lifecycle surface — the
/// <c>StartAsync</c>/<c>EnsureStartedAsync</c> gate, <c>RestartAsync</c>,
/// <c>DisposeAsync</c> gate-drain, and the typed <c>InvokeAsync</c> wrappers —
/// without a compile-time reference to the emitted assembly.
/// </summary>
public sealed class GeneratedOrderTrackingClient : IAsyncDisposable
{
    private readonly dynamic _client;

    public GeneratedOrderTrackingClient(Type hubClientType, HubConnection connection)
    {
        _client = Activator.CreateInstance(hubClientType, connection)
            ?? throw new InvalidOperationException("Could not construct generated OrderTrackingHubClient.");
    }

    public HubConnectionState State => (HubConnectionState)_client.State;

    public Task StartAsync(CancellationToken ct = default) => (Task)_client.StartAsync(ct);

    public Task StopAsync(CancellationToken ct = default) => (Task)_client.StopAsync(ct);

    public Task RestartAsync(CancellationToken ct = default) => (Task)_client.RestartAsync(ct);

    public Task SubscribeToOrderAsync(string orderId, CancellationToken ct = default)
        => (Task)_client.SubscribeToOrderAsync(orderId, ct);

    // The generated return type is Task<OrderTrackingSnapshot>. Returned as object so the
    // caller can read the (generated) snapshot record's members via dynamic — this is what
    // proves the GetSnapshot wire arity now matches the server (issue #22).
    public async Task<object?> GetSnapshotAsync(string orderId, CancellationToken ct = default)
        => await _client.GetSnapshotAsync(orderId, ct).ConfigureAwait(false);

    public ValueTask DisposeAsync() => (ValueTask)_client.DisposeAsync();
}
