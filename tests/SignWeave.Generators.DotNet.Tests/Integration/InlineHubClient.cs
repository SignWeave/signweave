using System.Reflection;
using Microsoft.AspNetCore.SignalR.Client;
using SignWeave.Core.Diagnostics;
using SignWeave.Core.IR;
using SignWeave.Generators.DotNet.Tests.Fixtures;
using SignWeave.Roslyn.Extraction;
using SignWeave.Tests.Backends;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// The whole .NET client generated from a hub backend's source (an <see cref="InlineBackend"/>),
/// compiled in memory, and reached the way an application reaches it: through the façade, with
/// the backend's address as its <c>BaseAddress</c>. The backend has to listen
/// (<c>HostAsync(…, listen: true)</c>): the façade builds its connections itself and sends
/// them over the network.
/// </summary>
internal sealed class InlineHubClient
{
    private readonly Assembly _assembly;

    private InlineHubClient(Assembly assembly, Model model, IReadOnlyList<EmittedFile> files, IReadOnlyList<SignWeaveDiagnostic> diagnostics)
    {
        _assembly = assembly;
        Model = model;
        Files = files;
        Diagnostics = diagnostics;
    }

    public Model Model { get; }

    public IReadOnlyList<EmittedFile> Files { get; }

    /// <summary>What the extractor reported for the backend.</summary>
    public IReadOnlyList<SignWeaveDiagnostic> Diagnostics { get; }

    /// <summary><c>Hubs/HubClients.cs</c>.</summary>
    public string HubClients => Files.Single(f => f.RelativePath == "Hubs/HubClients.cs").Contents.Replace("\r\n", "\n", StringComparison.Ordinal);

    /// <summary>The façade, <c>BackendClient.cs</c>.</summary>
    public string Facade => Files.Single(f => f.RelativePath == "BackendClient.cs").Contents.Replace("\r\n", "\n", StringComparison.Ordinal);

    /// <param name="source">The backend.</param>
    /// <param name="config">The <c>signweave.yaml</c> of the backend, for what it has to say itself.</param>
    public static InlineHubClient Generate(string source, SignWeave.Config.SignWeaveConfig? config = null)
        => Generate(InlineBackend.Compile(source), config);

    /// <param name="compilation">The backend, e.g. one that references a library (#254).</param>
    /// <param name="config">The <c>signweave.yaml</c> of the backend.</param>
    public static InlineHubClient Generate(Microsoft.CodeAnalysis.CSharp.CSharpCompilation compilation, SignWeave.Config.SignWeaveConfig? config = null)
    {
        var extraction = SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Backend",
            Target = "dotnet",
            Config = SignWeave.Tests.Shared.TestConfig.WithoutValidationArm(config),
        });
        var files = DotNetGenerator.Generate(extraction.Model, new GeneratorOptions
        {
            GeneratorVersion = "0.1.0-test",
            RootNamespace = "Backend.Client",
            EmitBanner = false,
        });
        return new InlineHubClient(GeneratedCodeCompiler.CompileWholeClient(files), extraction.Model, files, extraction.Diagnostics);
    }

    /// <summary>A generated type, e.g. a record of the backend.</summary>
    public Type Type(string name) => _assembly.GetTypes().Single(t => t.Name == name);

    /// <summary>
    /// The façade over the backend, with the options a test changes: <c>BackendClientOptions</c>
    /// as a <see langword="dynamic"/>.
    /// </summary>
    public IAsyncDisposable Connect(InlineBackend backend, Action<dynamic>? configure = null)
        => Connect(new Uri(backend.BaseUrl ?? throw new InvalidOperationException("The backend has to listen.")), configure);

    /// <summary>The façade over a backend at <paramref name="baseAddress"/>, also one where nothing listens.</summary>
    public IAsyncDisposable Connect(Uri baseAddress, Action<dynamic>? configure = null)
        => (IAsyncDisposable)Activator.CreateInstance(Type("BackendClient"), Options(baseAddress, configure))!;

    /// <summary>The <c>BackendClientOptions</c> for a backend at <paramref name="baseAddress"/>.</summary>
    public object Options(Uri baseAddress, Action<dynamic>? configure = null)
    {
        var options = Activator.CreateInstance(Type("BackendClientOptions"))!;
        dynamic dynamicOptions = options;
        dynamicOptions.BaseAddress = baseAddress;
        configure?.Invoke(dynamicOptions);
        return options;
    }

    /// <summary>
    /// An <c>Action&lt;BackendClientOptions&gt;</c>, as dependency injection takes it, from code that
    /// sets the options as a <see langword="dynamic"/>.
    /// </summary>
    public Delegate Configure(Action<dynamic> set)
    {
        var options = Type("BackendClientOptions");
        var parameter = System.Linq.Expressions.Expression.Parameter(options);
        var body = System.Linq.Expressions.Expression.Invoke(System.Linq.Expressions.Expression.Constant(set), System.Linq.Expressions.Expression.Convert(parameter, typeof(object)));
        return System.Linq.Expressions.Expression.Lambda(typeof(Action<>).MakeGenericType(options), body, parameter).Compile();
    }

    /// <summary>The hub client <c>client.Hubs.&lt;Hub&gt;</c> of a façade, as a <see langword="dynamic"/>.</summary>
    public static dynamic Hub(IAsyncDisposable facade, string hub)
    {
        var hubs = facade.GetType().GetProperty("Hubs")!.GetValue(facade)!;
        return hubs.GetType().GetProperty(hub)!.GetValue(hubs)!;
    }

    /// <summary>The names of the methods a hub client's interface declares, sorted, without its lifecycle.</summary>
    public string[] Methods(string hub)
        => _assembly.GetTypes().Single(t => t.IsInterface && t.Name == $"I{hub}HubClient")
            .GetMethods().Select(m => m.Name)
            .Except(["StartAsync", "StopAsync", "RestartAsync", "OnReconnecting", "OnReconnected", "OnClosed", "get_State", "get_ConnectionId", "DisposeAsync"])
            .Order(StringComparer.Ordinal).ToArray();

    /// <summary>
    /// Subscribes to an event of a hub client (<c>On&lt;Event&gt;</c>); the task completes with the
    /// event's arguments, joined by a space.
    /// </summary>
    public static Task<string> Next(object hubClient, string onMethod)
    {
        var method = hubClient.GetType().GetMethod(onMethod) ?? throw new InvalidOperationException($"{hubClient.GetType().Name} has no {onMethod}.");
        var handlerType = method.GetParameters().Single().ParameterType;
        var arguments = handlerType.IsGenericType ? handlerType.GetGenericArguments() : [];
        var received = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var parameters = arguments.Select((t, i) => System.Linq.Expressions.Expression.Parameter(t, "a" + i)).ToArray();
        var joined = System.Linq.Expressions.Expression.Call(
            typeof(InlineHubClient).GetMethod(nameof(Join), BindingFlags.NonPublic | BindingFlags.Static)!,
            System.Linq.Expressions.Expression.NewArrayInit(typeof(object), parameters.Select(p => System.Linq.Expressions.Expression.Convert(p, typeof(object)))));
        var body = System.Linq.Expressions.Expression.Call(System.Linq.Expressions.Expression.Constant(received), typeof(TaskCompletionSource<string>).GetMethod(nameof(TaskCompletionSource<string>.SetResult))!, joined);
        var handler = System.Linq.Expressions.Expression.Lambda(handlerType, body, parameters).Compile();
        method.Invoke(hubClient, [handler]);
        return WaitAsync(received.Task, onMethod);
    }

    /// <summary>
    /// How long a test waits for a hub event that is to arrive. The wait of <see cref="Next"/>
    /// begins before the façade connects, so it covers the connection as well. It stays below the
    /// 30 s <c>[Fact(Timeout = 30_000)]</c> of the tests that wait, so an event that does not come
    /// fails with its name instead of with xUnit's timeout (#328).
    /// </summary>
    public static readonly TimeSpan EventTimeout = TimeSpan.FromSeconds(20);

    private static async Task<string> WaitAsync(Task<string> received, string onMethod)
    {
        try
        {
            return await received.WaitAsync(EventTimeout);
        }
        catch (TimeoutException e)
        {
            throw new TimeoutException($"{onMethod} was not received within {EventTimeout.TotalSeconds} s.", e);
        }
    }

    private static string Join(object?[] values) => string.Join(" ", values.Select(v => v?.ToString() ?? "null"));

    /// <summary>A SignalR connection of the test's own to a hub of the backend, started.</summary>
    public static async Task<HubConnection> ConnectAsync(InlineBackend backend, string path)
    {
        var connection = new HubConnectionBuilder()
            .WithUrl(new Uri(new Uri(backend.BaseUrl ?? throw new InvalidOperationException("The backend has to listen.")), path))
            .Build();
        await connection.StartAsync();
        return connection;
    }

    /// <summary>What a raw invocation answers: the result as text, or the message of the error.</summary>
    public static async Task<string> InvokeAsync<T>(HubConnection connection, string method, params object?[] arguments)
    {
        try
        {
            return $"{await connection.InvokeCoreAsync<T>(method, arguments)}";
        }
        catch (Microsoft.AspNetCore.SignalR.HubException e)
        {
            return "error: " + e.Message;
        }
    }
}
