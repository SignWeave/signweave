using System.Collections.Concurrent;
using SignWeave.Core.IR;
using SignWeave.Generators.DotNet.Tests.Fixtures;
using SignWeave.Roslyn.Extraction;
using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #270, #287: whatever an action, a hub method, an event, a controller or a hub is called, the
/// .NET client compiles, and no member hides another. The names a generated type has itself
/// (the lifecycle of a hub client, the façade's containers, their fields, the members of
/// <c>object</c>) keep them; a member of the backend that would take one gets a trailing
/// underscore. What is invoked on the wire is unchanged.
/// </summary>
public sealed class MethodNameCompileTests
{
    private const string Source = """
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.AspNetCore.SignalR;

        namespace Backend;

        public record Item(int A);

        [ApiController, Route("api/m")]
        public class MController : ControllerBase
        {
            [HttpGet("a/{id}")] public Item A(int id) => new(id);
            [HttpPost("b")] public Item B(Item item) => item;
        }

        public interface IEvents { Task Got(Item item); Task Other(int a); }

        public class MHub : Hub<IEvents>
        {
            public Task<Item> Echo(Item item) => Task.FromResult(item);
            public Task Ping(int a) => Task.CompletedTask;
        }
        """;

    /// <summary>
    /// The names the generated types have themselves, as the backend's names that would give them
    /// (a method is called with <c>Async</c> behind its name, an event with <c>On</c> before it),
    /// and the words TypeScript reads otherwise.
    /// </summary>
    private static readonly string[] Words =
    [
        "Start", "Stop", "Restart", "StartAsync", "Dispose", "DisposeAsync", "EnsureStarted", "State", "ConnectionId",
        "Closed", "Reconnecting", "Reconnected", "Equals", "GetHashCode", "GetType", "ToString", "MemberwiseClone", "Finalize",
        "Http", "Json", "Requests", "Options", "BaseAddress", "Handlers", "Rest", "Hubs", "Connection", "ConnectGate", "Disposed",
        "Build", "New", "Constructor", "Then", "Item", "Value", "Client",
        // The URL of an operation (#272): its …Url method, the …Target method that builds it,
        // the helper it calls, and the type it returns.
        "Url", "Target", "AUrl", "ATarget", "RestRequests", "Uri",
    ];

    private static readonly Lazy<Model> Base = new(() => SymbolExtractor.ExtractFromCompilation(InlineBackend.Compile(Source), new ExtractionOptions
    {
        IrVersion = "0.1.0",
        GeneratorVersion = "0.1.0-test",
        SourceProjectName = "Backend",
        Target = "dotnet",
        Config = SignWeave.Tests.Shared.TestConfig.WithoutValidationArm(),
    }).Model);

    private static IReadOnlyList<EmittedFile> Generate(Model model) => DotNetGenerator.Generate(model, new GeneratorOptions
    {
        IrVersion = "0.1.0",
        GeneratorVersion = "0.1.0-test",
        RootNamespace = "Backend.Client",
        EmitBanner = false,
    });

    private static IEnumerable<(string Case, Model Model)> Cases()
    {
        var model = Base.Value;
        foreach (var word in Words)
        {
            yield return ($"action-{word}", model with { Rest = [.. model.Rest.Select(r => r with { Operations = [.. r.Operations.Select(o => o.Name == "A" ? o with { Name = word } : o)] })] });
            // A stream has its …Url method only (#272); an action next to one named like its URL.
            yield return ($"stream-{word}", model with
            {
                Rest = [.. model.Rest.Select(r => r with { Operations = [.. r.Operations.Select(o => o.Name == "A" ? o with { Name = word, IsStreaming = true, Responses = [] } : o)] })],
            });
            yield return ($"actions-{word}-{word}Url", model with
            {
                Rest = [.. model.Rest.Select(r => r with { Operations = [.. r.Operations.Select(o => o.Name == "A" ? o with { Name = word } : o.Name == "B" ? o with { Name = word + "Url" } : o)] })],
            });
            yield return ($"hub-method-{word}", model with { Hubs = [.. model.Hubs.Select(h => h with { ServerMethods = [.. h.ServerMethods.Select(m => m.Name == "Echo" ? m with { Name = word } : m)] })] });
            yield return ($"event-{word}", model with { Hubs = [.. model.Hubs.Select(h => h with { ReceiverMethods = [.. h.ReceiverMethods.Select(m => m.Name == "Got" ? m with { Name = word } : m)] })] });
            yield return ($"controller-{word}", model with { Rest = [.. model.Rest.Select(r => r with { Name = word })] });
            yield return ($"hub-{word}", model with { Hubs = [.. model.Hubs.Select(h => h with { Name = word })] });

            // A name next to its Async and underscore variants (#287): a renamed member must not
            // take a name another member of the hub has, or gets as well.
            yield return ($"hub-methods-{word}-{word}Async", HubMethods(model, word, word + "Async"));
            yield return ($"hub-methods-{word}-{word}_", HubMethods(model, word, word + "_"));
            yield return ($"events-{word}-{word}_", model with
            {
                Hubs = [.. model.Hubs.Select(h => h with
                {
                    ReceiverMethods = [.. h.ReceiverMethods.Select(m => m.Name == "Got" ? m with { Name = word } : m.Name == "Other" ? m with { Name = word + "_" } : m)],
                })],
            });
        }
    }

    private static Model HubMethods(Model model, string first, string second) => model with
    {
        Hubs = [.. model.Hubs.Select(h => h with
        {
            ServerMethods = [.. h.ServerMethods.Select(m => m.Name == "Echo" ? m with { Name = first } : m.Name == "Ping" ? m with { Name = second } : m)],
        })],
    };

    [Fact]
    public void Every_Name_Compiles_And_Hides_Nothing()
    {
        var failures = new ConcurrentBag<string>();
        // On half the processors: unbounded, the loop takes every thread of the pool, and the
        // hub tests that run meanwhile wait seconds for each message (#328).
        Parallel.ForEach(Cases(), new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) }, c =>
        {
            var problems = GeneratedCodeCompiler.Problems(Generate(c.Model));
            if (problems.Count > 0)
                failures.Add($"{c.Case}: {string.Join(" | ", problems.Take(2))}");
        });

        Assert.True(failures.IsEmpty, string.Join("\n", failures.Order(StringComparer.Ordinal)));
    }

    [Fact]
    public void A_Member_That_Would_Take_A_Name_Of_The_Hub_Client_Gets_A_Trailing_Underscore()
    {
        var model = Base.Value with
        {
            Hubs = [.. Base.Value.Hubs.Select(h => h with
            {
                ServerMethods = [.. h.ServerMethods.Select(m => m.Name == "Echo" ? m with { Name = "Start" } : m)],
                ReceiverMethods = [.. h.ReceiverMethods.Select(m => m.Name == "Got" ? m with { Name = "Closed" } : m)],
            })],
        };
        var hub = Generate(model).Single(f => f.RelativePath == "Hubs/HubClients.cs").Contents;

        Assert.Contains("StartAsync_(Item item, global::System.Threading.CancellationToken ct = default)", hub, StringComparison.Ordinal);
        Assert.Contains("global::System.IDisposable OnClosed_(global::System.Action<Item> handler)", hub, StringComparison.Ordinal);
        // The doc of each says why, so a search for StartAsync or OnClosed finds them.
        Assert.Contains("/// <summary>Hub method Start of the backend. Named StartAsync_ here because the client has a member StartAsync of its own.</summary>", hub, StringComparison.Ordinal);
        Assert.Contains("/// <summary>Event Closed of the backend. Named OnClosed_ here because the client has a member OnClosed of its own.</summary>", hub, StringComparison.Ordinal);
        // SignalR still calls them by their own names.
        Assert.Contains("InvokeAsync<Item>(\"Start\"", hub, StringComparison.Ordinal);
        Assert.Contains("On<Item>(\"Closed\", handler)", hub, StringComparison.Ordinal);
    }

    private const string Lifecycle = """
        using Microsoft.AspNetCore.Builder;
        using Microsoft.AspNetCore.SignalR;
        using Microsoft.Extensions.DependencyInjection;

        namespace Backend;

        public static class Startup
        {
            public static void Configure(IServiceCollection services) => services.AddSignalR();
            public static void Map(WebApplication app) => app.MapHub<GameHub>("/hubs/game");
        }

        public interface IGameClient { Task Closed(int round); }

        public class GameHub : Hub<IGameClient>
        {
            public async Task<int> Start(int round)
            {
                await Clients.Caller.Closed(round);
                return round + 1;
            }
        }
        """;

    [Fact(Timeout = 30_000)]
    public async Task A_Hub_Method_And_An_Event_Named_Like_The_Lifecycle_Are_Called_And_Received()
    {
        // #287: StartAsync and OnClosed stay the lifecycle's; the hub's are StartAsync_ and OnClosed_.
        await using var backend = await InlineBackend.HostAsync(Lifecycle, listen: true);
        await using var facade = InlineHubClient.Generate(Lifecycle).Connect(backend);
        var hub = InlineHubClient.Hub(facade, "Game");
        var closed = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var subscription = (IDisposable)hub.OnClosed_((Action<int>)closed.SetResult);

        Assert.Equal(4, (int)await hub.StartAsync_(3));
        Assert.Equal(3, await closed.Task.WaitAsync(InlineHubClient.EventTimeout));
    }

    [Fact]
    public void The_Whole_Client_Compiles()
    {
        var extraction = SymbolExtractor.ExtractFromCompilation(InlineBackend.Compile("""
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.AspNetCore.SignalR;

            namespace Backend;

            public record Item(int A);

            [ApiController, Route("api/new")]
            public class NewController : ControllerBase
            {
                [HttpGet("{id}")] public Item New(int id) => new(id);
                [HttpPost("c")] public Item Constructor(Item item) => item;
                [HttpPost("p")] public Item Prototype(Item item) => item;
            }

            [ApiController, Route("api/constructor")]
            public class ConstructorController : ControllerBase
            {
                [HttpGet] public Item Get() => new(1);
            }

            public interface IEvents { Task New(Item item); Task Constructor(int a); }

            public class NewHub : Hub<IEvents>
            {
                public Task<Item> New(Item item) => Task.FromResult(item);
                public Task Constructor(int a) => Task.CompletedTask;
            }
            """), new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Backend",
            Target = "dotnet",
            Config = SignWeave.Tests.Shared.TestConfig.WithoutValidationArm(),
        });

        var assembly = GeneratedCodeCompiler.CompileWholeClient(Generate(extraction.Model));

        var rest = assembly.GetTypes().Single(t => t.Name == "INewClient");
        // Each operation has its …Async method and its …Url method (#272).
        Assert.Equal(
            ["ConstructorAsync", "ConstructorUrl", "NewAsync", "NewUrl", "PrototypeAsync", "PrototypeUrl"],
            rest.GetMethods().Select(m => m.Name).Order(StringComparer.Ordinal));
        var hub = assembly.GetTypes().Single(t => t.Name == "INewHubClient");
        Assert.Contains("NewAsync", hub.GetMethods().Select(m => m.Name));
        Assert.Contains("OnNew", hub.GetMethods().Select(m => m.Name));
        Assert.Contains("Constructor", assembly.GetTypes().Single(t => t.Name == "BackendRestClients").GetProperties().Select(p => p.Name));
    }
}
