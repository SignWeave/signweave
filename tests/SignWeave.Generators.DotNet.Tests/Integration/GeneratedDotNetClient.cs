using System.Reflection;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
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
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "SampleBackend",
            Target = "dotnet",
        });

        var files = DotNetGenerator.Generate(extraction.Model, new GeneratorOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            RootNamespace = "SampleBackend.Client",
            EmitBanner = false,
        });

        // 2. Compile every emitted C# file against the live runtime + SignalR client
        //    assemblies, so the generated OrderTrackingHubClient(HubConnection) ctor binds
        //    to the exact HubConnection type the test constructs at runtime.
        var trees = files
            .Where(f => f.RelativePath.EndsWith(".cs", StringComparison.Ordinal))
            .Select(f => CSharpSyntaxTree.ParseText(
                f.Contents, new CSharpParseOptions(LanguageVersion.CSharp12), f.RelativePath))
            .ToList();

        var csharp = CSharpCompilation.Create(
            "SampleBackend.Client.Generated." + Guid.NewGuid().ToString("N"),
            trees,
            BuildReferences(),
            new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: NullableContextOptions.Enable,
                optimizationLevel: OptimizationLevel.Release));

        using var peStream = new MemoryStream();
        var result = csharp.Emit(peStream);
        if (!result.Success)
        {
            var errors = result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error);
            throw new InvalidOperationException(
                "Freshly generated .NET client failed to compile in-process:\n"
                + string.Join("\n", errors));
        }

        return Assembly.Load(peStream.ToArray());
    }

    private static IReadOnlyList<MetadataReference> BuildReferences()
    {
        var refs = new List<MetadataReference>();

        var tpa = (string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")
            ?? throw new InvalidOperationException("TRUSTED_PLATFORM_ASSEMBLIES not set; net8.0+ required.");

        foreach (var path in tpa.Split(Path.PathSeparator))
        {
            var name = Path.GetFileName(path);
            if (name.StartsWith("System.", StringComparison.Ordinal)
                || name.StartsWith("Microsoft.AspNetCore.", StringComparison.Ordinal)
                || name == "Microsoft.Net.Http.Headers.dll" // EntityTagHeaderValue, an optional TypedResults.File parameter
                || name.StartsWith("Microsoft.Extensions.", StringComparison.Ordinal)
                || name is "mscorlib.dll" or "netstandard.dll" or "Microsoft.CSharp.dll")
            {
                refs.Add(MetadataReference.CreateFromFile(path));
            }
        }

        // Guarantee the SignalR client assembly the test itself uses is referenced, so the
        // generated HubConnection type is identical to the runtime one.
        refs.Add(MetadataReference.CreateFromFile(typeof(HubConnection).Assembly.Location));

        return refs
            .Cast<PortableExecutableReference>()
            .GroupBy(r => r.FilePath, StringComparer.OrdinalIgnoreCase)
            .Select(g => (MetadataReference)g.First())
            .ToList();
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
