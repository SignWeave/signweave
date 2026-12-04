using Microsoft.AspNetCore.Http.Connections.Client;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #89: the façade's requests go through a handler or an <see cref="HttpClient"/> of the caller.
/// The backend is hosted in memory (TestServer), which only its own handler reaches, so a call
/// that arrives is one that went through the handler; a <see cref="DelegatingHandler"/> in front
/// of it counts what passes. The token of <c>AccessTokenProvider</c> goes with every request,
/// also through a caller's client, which the façade never changes; the hub connections negotiate
/// and poll through the same handler.
/// </summary>
public sealed class HttpPipelineRoundTripTests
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
            public static void Map(WebApplication app) => app.MapHub<PingHub>("/hubs/ping");
        }

        [ApiController, Route("api/echo")]
        public sealed class EchoController : ControllerBase
        {
            [HttpGet]
            public string Get() => $"auth={Request.Headers.Authorization} caller={Request.Headers["X-Caller"]}";
        }

        public interface IPingEvents { }

        public class PingHub : Hub<IPingEvents>
        {
            public string Ping() => $"pong {Context.GetHttpContext()!.Request.Headers.Authorization}";
        }
        """;

    private static readonly Lazy<InlineHubClient> Client = new(() => InlineHubClient.Generate(Source));

    /// <summary>Counts the requests that pass, and whether it was disposed.</summary>
    private sealed class Counting : DelegatingHandler
    {
        public Counting() { }

        public Counting(HttpMessageHandler inner) : base(inner) { }

        public int Requests;
        public bool Disposed;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Requests);
            return base.SendAsync(request, cancellationToken);
        }

        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }
    }

    private static Func<CancellationToken, Task<string?>> Token(string? token) => _ => Task.FromResult(token);

    private static async Task<string> GetAsync(IAsyncDisposable facade)
    {
        dynamic rest = facade.GetType().GetProperty("Rest")!.GetValue(facade)!;
        return (await rest.Echo.GetAsync(CancellationToken.None)).EnsureSuccess();
    }

    /// <summary>A hub connection on a test server: it has no WebSockets.</summary>
    private static readonly Action<IHubConnectionBuilder> LongPolling =
        b => b.Services.Configure<HttpConnectionOptions>(c => c.Transports = HttpTransportType.LongPolling);

    [Fact(Timeout = 30_000)]
    public async Task Rest_Calls_Go_Through_The_Handler_Of_The_Options_With_The_Token()
    {
        await using var backend = await InlineBackend.HostAsync(Source);
        var handlers = new List<Counting>();
        var facade = Client.Value.Connect(backend.BaseAddress, o =>
        {
            o.AccessTokenProvider = Token("t0k3n");
            o.HttpMessageHandler = (Func<HttpMessageHandler>)(() =>
            {
                var handler = new Counting(backend.CreateHandler());
                handlers.Add(handler);
                return handler;
            });
        });

        // Asked for when the REST clients are first used, not before.
        Assert.Empty(handlers);
        Assert.Equal("auth=Bearer t0k3n caller=", await GetAsync(facade));
        Assert.Equal("auth=Bearer t0k3n caller=", await GetAsync(facade));
        var rest = Assert.Single(handlers);
        Assert.Equal(2, rest.Requests);

        // The façade owns the handler it asked for.
        await facade.DisposeAsync();
        Assert.True(rest.Disposed);
    }

    [Fact(Timeout = 30_000)]
    public async Task A_Hub_Connection_Negotiates_And_Polls_Through_The_Handler_Of_The_Options()
    {
        await using var backend = await InlineBackend.HostAsync(Source);
        var handlers = new List<Counting>();
        var facade = Client.Value.Connect(backend.BaseAddress, o =>
        {
            o.AccessTokenProvider = Token("t0k3n");
            o.HttpMessageHandler = (Func<HttpMessageHandler>)(() =>
            {
                var handler = new Counting(backend.CreateHandler());
                lock (handlers)
                    handlers.Add(handler);
                return handler;
            });
            o.ConfigureAllHubs = LongPolling;
        });

        var hub = InlineHubClient.Hub(facade, "Ping");
        Assert.Equal("pong Bearer t0k3n", await hub.PingAsync(CancellationToken.None));
        Counting connection;
        lock (handlers)
            connection = Assert.Single(handlers);
        Assert.True(connection.Requests >= 2, $"{connection.Requests} requests"); // negotiate, then the polls

        // A restart connects anew: SignalR asks for another handler, and disposes the one it had.
        await hub.RestartAsync(CancellationToken.None);
        Assert.Equal("pong Bearer t0k3n", await hub.PingAsync(CancellationToken.None));
        lock (handlers)
            Assert.Equal(2, handlers.Count);
        Assert.True(connection.Disposed);

        await facade.DisposeAsync();
        lock (handlers)
            Assert.All(handlers, h => Assert.True(h.Disposed));
    }

    [Fact(Timeout = 30_000)]
    public async Task A_Factory_That_Returns_A_Handler_In_Use_Again_Is_Refused()
    {
        await using var backend = await InlineBackend.HostAsync(Source);
        var shared = new Counting(backend.CreateHandler());
        var facade = Client.Value.Connect(backend.BaseAddress, o =>
        {
            o.HttpMessageHandler = (Func<HttpMessageHandler>)(() => shared);
            o.ConfigureAllHubs = LongPolling;
        });
        Assert.Equal("auth= caller=", await GetAsync(facade));

        // The hub's connection asks for one as well, and would dispose the REST clients' with its own.
        var hub = InlineHubClient.Hub(facade, "Ping");
        Exception failure = await Assert.ThrowsAnyAsync<Exception>(() => (Task)hub.PingAsync(CancellationToken.None));
        var refusal = Assert.IsType<InvalidOperationException>(failure.GetBaseException());
        Assert.Contains("DisposeHttpMessageHandlers", refusal.Message, StringComparison.Ordinal);
        await facade.DisposeAsync();
    }

    [Fact(Timeout = 30_000)]
    public async Task A_Shared_Handler_Is_Neither_Refused_Nor_Disposed_When_The_Options_Say_So()
    {
        await using var backend = await InlineBackend.HostAsync(Source);
        var shared = new Counting(backend.CreateHandler());
        var facade = Client.Value.Connect(backend.BaseAddress, o =>
        {
            o.HttpMessageHandler = (Func<HttpMessageHandler>)(() => shared);
            o.DisposeHttpMessageHandlers = false;
            o.ConfigureAllHubs = LongPolling;
        });

        Assert.Equal("auth= caller=", await GetAsync(facade));
        var hub = InlineHubClient.Hub(facade, "Ping");
        Assert.Equal("pong ", await hub.PingAsync(CancellationToken.None));
        await hub.RestartAsync(CancellationToken.None);
        Assert.Equal("pong ", await hub.PingAsync(CancellationToken.None));

        await facade.DisposeAsync();
        Assert.False(shared.Disposed);
    }

    [Fact(Timeout = 30_000)]
    public async Task Rest_Calls_Go_Through_An_HttpClient_Of_The_Caller_With_The_Token_And_It_Is_Not_Changed()
    {
        await using var backend = await InlineBackend.HostAsync(Source);
        var counting = new Counting(backend.CreateHandler());
        using var http = new HttpClient(counting);
        http.DefaultRequestHeaders.Add("X-Caller", "mine");
        // A client that sent requests already: its settings are fixed.
        Assert.Equal("auth= caller=mine", await (await http.GetAsync(new Uri(backend.BaseAddress, "api/echo"))).Content.ReadAsStringAsync());
        var facade = Client.Value.Connect(backend.BaseAddress, o =>
        {
            o.AccessTokenProvider = Token("t0k3n");
            o.HttpClient = http;
        });

        Assert.Equal("auth=Bearer t0k3n caller=mine", await GetAsync(facade));
        Assert.Equal(2, counting.Requests);
        // No BaseAddress is given to it: the façade sends absolute URLs.
        Assert.Null(http.BaseAddress);
        Assert.DoesNotContain(http.DefaultRequestHeaders, h => h.Key == "Authorization");

        await facade.DisposeAsync();
        Assert.False(counting.Disposed);
        Assert.Equal("auth= caller=mine", await (await http.GetAsync(new Uri(backend.BaseAddress, "api/echo"))).Content.ReadAsStringAsync());
    }

    [Theory(Timeout = 30_000)]
    [InlineData("t0k3n", "auth=Bearer t0k3n caller=")]
    [InlineData(null, "auth=Bearer theirs caller=")]
    public async Task The_Token_Of_The_Provider_Wins_Over_An_Authorization_Header_Of_The_Callers_Client(string? token, string arrives)
    {
        await using var backend = await InlineBackend.HostAsync(Source);
        using var http = new HttpClient(backend.CreateHandler());
        http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", "theirs");
        await using var facade = Client.Value.Connect(backend.BaseAddress, o =>
        {
            o.AccessTokenProvider = Token(token);
            o.HttpClient = http;
        });

        Assert.Equal(arrives, await GetAsync(facade));
    }

    [Fact(Timeout = 30_000)]
    public async Task The_Base_Address_Of_The_Callers_Client_Serves_Rest_And_The_Hubs_Where_The_Options_Have_None()
    {
        await using var backend = await InlineBackend.HostAsync(Source);
        using var http = new HttpClient(backend.CreateHandler()) { BaseAddress = backend.BaseAddress };
        await using var facade = Client.Value.Connect(backend.BaseAddress, o =>
        {
            o.BaseAddress = null;
            o.HttpClient = http;
            o.HttpMessageHandler = (Func<HttpMessageHandler>)backend.CreateHandler;
            o.ConfigureAllHubs = LongPolling;
        });

        Assert.Equal("auth= caller=", await GetAsync(facade));
        Assert.Equal("pong ", await InlineHubClient.Hub(facade, "Ping").PingAsync(CancellationToken.None));
    }

    [Fact]
    public void Two_Base_Addresses_That_Differ_Are_Refused_With_Both()
    {
        using var http = new HttpClient { BaseAddress = new Uri("http://one.example/") };

        var failure = Assert.ThrowsAny<Exception>(() => Client.Value.Connect(new Uri("http://two.example/"), o => o.HttpClient = http));

        var refusal = Assert.IsType<ArgumentException>(failure.GetBaseException());
        Assert.Contains("http://one.example/", refusal.Message, StringComparison.Ordinal);
        Assert.Contains("http://two.example/", refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Without_Any_Base_Address_The_Facade_Says_It_Needs_One()
    {
        using var http = new HttpClient();

        var failure = Assert.ThrowsAny<Exception>(() => Client.Value.Connect(new Uri("http://two.example/"), o =>
        {
            o.BaseAddress = null;
            o.HttpClient = http;
        }));

        Assert.Contains("BaseAddress is required", Assert.IsType<ArgumentException>(failure.GetBaseException()).Message, StringComparison.Ordinal);
    }

    [Fact(Timeout = 30_000)]
    public async Task With_Dependency_Injection_A_Handler_Of_IHttpClientFactory_Is_Plugged_In_Through_The_Options()
    {
        await using var backend = await InlineBackend.HostAsync(Source);
        var counting = new List<Counting>();
        var services = new ServiceCollection();
        services.AddHttpClient("backend")
            .ConfigurePrimaryHttpMessageHandler(() => backend.CreateHandler())
            .AddHttpMessageHandler(() =>
            {
                var handler = new Counting();
                counting.Add(handler);
                return handler;
            });
        var options = Client.Value.Type("BackendClientOptions");
        // services.Configure<BackendClientOptions>(o => …), as Add<Name>Client does, and the
        // handler from the factory, which hands out one handler for a while: shared, not disposed.
        typeof(OptionsServiceCollectionExtensions).GetMethods()
            .Single(m => m.Name == "Configure" && m.GetParameters().Length == 2)
            .MakeGenericMethod(options)
            .Invoke(null, [services, Delegate(options, o =>
            {
                o.BaseAddress = backend.BaseAddress;
                o.DisposeHttpMessageHandlers = false;
                o.ConfigureAllHubs = LongPolling;
            })]);
        services.AddSingleton(typeof(Microsoft.Extensions.Options.IConfigureOptions<>).MakeGenericType(options), sp =>
            Activator.CreateInstance(typeof(Microsoft.Extensions.Options.ConfigureOptions<>).MakeGenericType(options),
                Delegate(options, o => o.HttpMessageHandler = (Func<HttpMessageHandler>)(() => sp.GetRequiredService<IHttpMessageHandlerFactory>().CreateHandler("backend"))))!);
        services.AddSingleton(Client.Value.Type("BackendClient"));
        await using var provider = services.BuildServiceProvider();

        var facade = (IAsyncDisposable)provider.GetRequiredService(Client.Value.Type("BackendClient"));

        Assert.Equal("auth= caller=", await GetAsync(facade));
        Assert.Equal("pong ", await InlineHubClient.Hub(facade, "Ping").PingAsync(CancellationToken.None));
        Assert.True(Assert.Single(counting).Requests >= 3);
    }

    /// <summary>An <c>Action&lt;T&gt;</c> of the generated options type, from code that sets them as a <see langword="dynamic"/>.</summary>
    private static Delegate Delegate(Type options, Action<dynamic> set)
    {
        var parameter = System.Linq.Expressions.Expression.Parameter(options);
        var body = System.Linq.Expressions.Expression.Invoke(System.Linq.Expressions.Expression.Constant(set), System.Linq.Expressions.Expression.Convert(parameter, typeof(object)));
        return System.Linq.Expressions.Expression.Lambda(typeof(Action<>).MakeGenericType(options), body, parameter).Compile();
    }
}
