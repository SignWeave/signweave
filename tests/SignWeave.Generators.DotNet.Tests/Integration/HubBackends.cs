namespace SignWeave.Tests.Backends;

/// <summary>
/// The sources of the hub backends that tests host with <see cref="InlineBackend"/> (with
/// <c>listen: true</c>, so a client connects as it would to a deployed backend) and generate
/// both client families from. A test first pins with a SignalR connection of its own what the
/// framework does with the source, then holds the generated clients to it.
/// </summary>
internal static class HubBackends
{
    /// <summary>The usings and the registration every hub backend has.</summary>
    private const string Prelude = """
        using Microsoft.AspNetCore.Builder;
        using Microsoft.AspNetCore.SignalR;
        using Microsoft.Extensions.DependencyInjection;
        using SignWeave;

        namespace Backend;

        """;

    /// <summary>#174: the name SignalR calls a hub method and an event by.</summary>
    public const string MethodNames = Prelude + """
        public static class Startup
        {
            public static void Configure(IServiceCollection services) => services.AddSignalR();
            public static void Map(WebApplication app) => app.MapHub<FeedHub>("/hubs/feed");
        }

        public interface IFeedClient
        {
            [HubMethodName("tock")] Task Ticked(int n);
            Task Plain(string text);
        }

        public class FeedHub : Hub<IFeedClient>
        {
            [HubMethodName("ticks")] public Task<int> Counter() => Task.FromResult(7);
            public Task<string> LoadAsync() => Task.FromResult("load");
            [ClientRename("Fetch"), HubMethodName("wire")] public Task<string> Original() => Task.FromResult("original");

            public async Task Emit(int n)
            {
                await Clients.Caller.Ticked(n);
                await Clients.Caller.Plain("p" + n);
            }
        }
        """;

    /// <summary>#174: the <c>[HubMethodName]</c> of a method an override overrides.</summary>
    public const string OverriddenNames = Prelude + """
        public static class Startup
        {
            public static void Configure(IServiceCollection services) => services.AddSignalR();
            public static void Map(WebApplication app) => app.MapHub<MidHub>("/hubs/mid");
        }

        public interface INone { }

        [HubReceiver(typeof(INone))]
        public abstract class BaseHub : Hub
        {
            [HubMethodName("post")] public virtual Task<string> Send(string text) => Task.FromResult("base " + text);
            [HubMethodName("first")] public virtual Task<string> Renamed() => Task.FromResult("base");
        }

        public class MidHub : BaseHub
        {
            public override Task<string> Send(string text) => Task.FromResult("mid " + text);
            [HubMethodName("second")] public override Task<string> Renamed() => Task.FromResult("mid");
        }
        """;

    /// <summary>#174: a method named like the inherited <c>[HubMethodName]</c> of another.</summary>
    public const string OverriddenNameTaken = Prelude + """
        public static class Startup
        {
            public static void Configure(IServiceCollection services) => services.AddSignalR();
            public static void Map(WebApplication app) => app.MapHub<TakenHub>("/hubs/taken");
        }

        public abstract class BaseHub : Hub
        {
            [HubMethodName("post")] public virtual Task<string> Send(string text) => Task.FromResult(text);
        }

        public class TakenHub : BaseHub
        {
            public override Task<string> Send(string text) => Task.FromResult(text);
            public Task<string> Post() => Task.FromResult("post");
            public Task<int> Ping() => Task.FromResult(1);
        }
        """;

    /// <summary>#174: two hub methods of one name, by overloading.</summary>
    public const string Overloads = Prelude + """
        public static class Startup
        {
            public static void Configure(IServiceCollection services) => services.AddSignalR();
            public static void Map(WebApplication app) => app.MapHub<TwiceHub>("/hubs/twice");
        }

        public class TwiceHub : Hub
        {
            public Task<int> Add(int a) => Task.FromResult(a);
            public Task<int> Add(int a, int b) => Task.FromResult(a + b);
            public Task<string> Echo(string text) => Task.FromResult(text);
        }
        """;

    /// <summary>#174: two hub methods of one name, by <c>[HubMethodName]</c>.</summary>
    public const string SharedName = Prelude + """
        public static class Startup
        {
            public static void Configure(IServiceCollection services) => services.AddSignalR();
            public static void Map(WebApplication app) => app.MapHub<SameHub>("/hubs/same");
        }

        public class SameHub : Hub
        {
            [HubMethodName("echo")] public Task<string> Shout(string text) => Task.FromResult(text.ToUpperInvariant());
            public Task<string> Echo(string text) => Task.FromResult(text);
            public Task<int> Ping() => Task.FromResult(1);
        }
        """;

    /// <summary>
    /// #69: methods a hub has from its base classes, and events a receiver interface has from
    /// the interfaces it extends.
    /// </summary>
    public const string Inheritance = Prelude + """
        public static class Startup
        {
            public static void Configure(IServiceCollection services) => services.AddSignalR();

            public static void Map(WebApplication app)
            {
                app.MapHub<DerivedHub>("/hubs/derived");
                app.MapHub<PlainHub>("/hubs/plain");
            }
        }

        public interface ICommonEvents
        {
            Task Notice(string text);
        }

        public interface IDerivedEvents : ICommonEvents
        {
            Task Tick(int n);
        }

        public abstract class BaseHub<T> : Hub<T> where T : class, ICommonEvents
        {
            public Task<string> Join(string group) => Task.FromResult("join " + group);
            public virtual Task<string> Greet() => Task.FromResult("base greet");
            public abstract Task<string> Shape();
            [HubMethodName("named")] public Task<string> WithName() => Task.FromResult("named");
            [ClientExclude] public Task<string> Skipped() => Task.FromResult("skipped");
            public static Task<string> Static() => Task.FromResult("static");
            protected Task<string> Protected() => Task.FromResult("protected");
            internal Task<string> Internal() => Task.FromResult("internal");
            public override string ToString() => "base";
            public Task Announce(string text) => Clients.Caller.Notice(text);
        }

        public class DerivedHub : BaseHub<IDerivedEvents>
        {
            public Task<int> Ping() => Task.FromResult(1);
            public override Task<string> Greet() => Task.FromResult("derived greet");
            public override Task<string> Shape() => Task.FromResult("derived shape");
            public Task Count(int n) => Clients.Caller.Tick(n);
        }

        public class PlainHub : Hub
        {
            public Task<int> Ping() => Task.FromResult(2);
        }
        """;

    /// <summary>
    /// #63: events a plain <c>Hub</c> sends with <c>SendAsync</c> and declares with
    /// <c>[HubSendEvent]</c>; <c>[HubReceiver]</c> on a base hub; and a plain hub that declares none.
    /// </summary>
    public const string SendEvents = Prelude + """
        public static class Startup
        {
            // The payload types are typed with the REST serializer's settings (#62): with
            // AddControllers they are the framework's camelCase, as the hub protocol writes them.
            public static void Configure(IServiceCollection services)
            {
                services.AddControllers();
                services.AddSignalR();
            }

            public static void Map(WebApplication app)
            {
                app.MapHub<ChatHub>("/hubs/chat");
                app.MapHub<MixedHub>("/hubs/mixed");
                app.MapHub<LegacyHub>("/hubs/legacy");
                app.MapHub<SilentHub>("/hubs/silent");
            }
        }

        public record ChatMessage(string Author, string Text);

        [HubSendEvent("MessageReceived", typeof(ChatMessage))]
        [HubSendEvent("userJoined", typeof(string), typeof(int))]
        [HubSendEvent("Cleared")]
        public class ChatHub : Hub
        {
            public async Task Send(ChatMessage message)
            {
                await Clients.Caller.SendAsync("MessageReceived", message);
                await Clients.Caller.SendAsync("userJoined", message.Author, 2);
                await Clients.Caller.SendAsync("Cleared");
            }
        }

        public interface IMixedClient
        {
            Task Typed(string text);
        }

        // An event of the receiver interface, an extra one, and one declared twice.
        [HubSendEvent("Extra", typeof(int))]
        [HubSendEvent("Typed", typeof(int))]
        public class MixedHub(IHubContext<MixedHub> untyped) : Hub<IMixedClient>
        {
            public async Task Run()
            {
                await Clients.Caller.Typed("t");
                await untyped.Clients.Client(Context.ConnectionId).SendAsync("Extra", 3);
            }
        }

        public interface ILegacyClient
        {
            Task Notify(string text);
        }

        [HubReceiver(typeof(ILegacyClient))]
        public abstract class LegacyBase : Hub
        {
        }

        public class LegacyHub : LegacyBase
        {
            public Task Run() => Clients.Caller.SendAsync("Notify", "legacy");
        }

        public class SilentHub : Hub
        {
            public Task Run() => Clients.Caller.SendAsync("Unseen", 1);
        }
        """;

    /// <summary>#64: the forms of <c>MapHub</c> a backend maps its hubs with.</summary>
    public const string Routes = Prelude + """
        using Microsoft.AspNetCore.Routing;

        public static class Paths
        {
            public const string Root = "/rt";
            public const string Const = Root + "/const";
            public static readonly string ReadOnly = "/rt/readonly";
        }

        public static class Startup
        {
            public static void Configure(IServiceCollection services) => services.AddSignalR();

            public static void Map(WebApplication app)
            {
                app.MapHub<LiteralHub>("/rt/literal");
                app.MapHub<OptionsHub>("/rt/options", o => o.ApplicationMaxBufferSize = 64 * 1024);
                app.MapHub<ConstHub>(Paths.Const);
                app.MapHub<SlashlessHub>("rt/slashless");
                app.MapGroup("/rt").MapHub<GroupHub>("/group");
                var api = app.MapGroup("/api").WithMetadata("hubs");
                var v1 = api.MapGroup("v1/");
                v1.MapHub<NestedHub>("nested");
                app.MapHelperHubs();
                app.MapGroup("/grp").MapHelperHubsInGroup();
                app.MapHub<ReadOnlyHub>(Paths.ReadOnly);
                app.MapHub<TenantHub>("/rt/{tenant}/hub");
            }
        }

        public static class HubRoutes
        {
            public static void MapHelperHubs(this IEndpointRouteBuilder endpoints) => endpoints.MapHub<HelperHub>("/rt/helper");
            public static void MapHelperHubsInGroup(this IEndpointRouteBuilder endpoints) => endpoints.MapHub<InGroupHub>("/inner");
        }

        public interface INone { }

        [HubReceiver(typeof(INone))]
        public abstract class PingHub : Hub
        {
            public Task<string> Ping() => Task.FromResult(GetType().Name);
        }

        public class LiteralHub : PingHub { }
        public class OptionsHub : PingHub { }
        public class ConstHub : PingHub { }
        public class SlashlessHub : PingHub { }
        public class GroupHub : PingHub { }
        public class NestedHub : PingHub { }
        public class HelperHub : PingHub { }
        public class InGroupHub : PingHub { }
        public class ReadOnlyHub : PingHub { }
        public class TenantHub : PingHub { }
        public class UnmappedHub : PingHub { }
        """;

    /// <summary>
    /// #64: forms whose path a reading of the calls alone gets wrong: a group from a helper of
    /// the backend, a reassigned local, a branch of the pipeline, a hub mapped twice, and a
    /// mapping in code that never runs.
    /// </summary>
    public const string RouteTraps = Prelude + """
        using Microsoft.AspNetCore.Routing;

        // Nobody calls it, and it stands before the call that runs: the hub is not mapped here.
        public static class Legacy
        {
            public static void Old(WebApplication app) => app.MapHub<LiveHub>("/old");
        }

        public static class Startup
        {
            public static void Configure(IServiceCollection services) => services.AddSignalR();

            public static void Map(WebApplication app)
            {
                app.MapApi().MapHub<HelperGroupHub>("/helper");
                app.MapApi().WithMetadata("m").MapGroup("/v2").MapHub<DeepHelperHub>("/deep");
                app.MapOddGroup().MapHub<OddHelperHub>("/odd");
                var g = app.MapGroup("/first");
                g = app.MapGroup("/second");
                g.MapHub<ReassignedHub>("/r");
                app.Map("/branch", b =>
                {
                    b.UseRouting();
                    b.UseEndpoints(e => e.MapHub<BranchHub>("/b"));
                });
                app.MapHub<TwiceHub>("/twice/one");
                app.MapHub<TwiceHub>("/twice/two");
                app.MapHub<LiveHub>("/live");
            }
        }

        public static class ApiRoutes
        {
            public static RouteGroupBuilder MapApi(this IEndpointRouteBuilder endpoints) => endpoints.MapGroup("/api");

            public static RouteGroupBuilder MapOddGroup(this IEndpointRouteBuilder endpoints)
            {
                var prefix = System.Environment.GetEnvironmentVariable("NO_SUCH_VARIABLE") ?? "/odd-group";
                return endpoints.MapGroup(prefix);
            }
        }

        public interface INone { }

        [HubReceiver(typeof(INone))]
        public abstract class PingHub : Hub
        {
            public Task<string> Ping() => Task.FromResult(GetType().Name);
        }

        public class HelperGroupHub : PingHub { }
        public class DeepHelperHub : PingHub { }
        public class OddHelperHub : PingHub { }
        public class ReassignedHub : PingHub { }
        public class BranchHub : PingHub { }
        public class TwiceHub : PingHub { }
        public class LiveHub : PingHub { }
        """;

    /// <summary>#64: <c>UsePathBase</c> in front of a mapped hub.</summary>
    public const string PathBase = Prelude + """
        public static class Startup
        {
            public static void Configure(IServiceCollection services) => services.AddSignalR();

            public static void Map(WebApplication app)
            {
                app.UsePathBase("/base");
                app.UseRouting();
                app.MapHub<BasedHub>("/hubs/based");
            }
        }

        public interface INone { }

        [HubReceiver(typeof(INone))]
        public class BasedHub : Hub
        {
            public Task<string> Ping() => Task.FromResult(Context.GetHttpContext()!.Request.PathBase.Value ?? "");
        }
        """;

    /// <summary>
    /// #173: parameters named like a keyword of C# or TypeScript, or like a name the generated
    /// hub clients declare themselves.
    /// </summary>
    public const string ParameterNames = Prelude + """
        public static class Startup
        {
            public static void Configure(IServiceCollection services) => services.AddSignalR();
            public static void Map(WebApplication app) => app.MapHub<OddHub>("/hubs/odd");
        }

        public interface IOddClient
        {
            Task Removed(string delete, string function, string handler, string @class, string wrapped);
        }

        public class OddHub : Hub<IOddClient>
        {
            public Task<string> Send(string @event, string @class, string @default) => Task.FromResult($"{@event} {@class} {@default}");
            public Task<string> Remove(string delete, string function, string connection, string arguments) => Task.FromResult($"{delete} {function} {connection} {arguments}");
            public Task<string> Find(string ct, string _connection, string EnsureStartedAsync, string ct_) => Task.FromResult($"{ct} {_connection} {EnsureStartedAsync} {ct_}");
            public Task Emit() => Clients.Caller.Removed("d", "f", "h", "c", "w");
        }
        """;

    /// <summary>#474: hub methods whose result can be null, each called with whether it is.</summary>
    public const string NullableResults = Prelude + """
        public static class Startup
        {
            public static void Configure(IServiceCollection services) => services.AddSignalR();
            public static void Map(WebApplication app) => app.MapHub<DeskHub>("/hubs/desk");
        }

        public sealed record Note(string Text);

        [HubReceiver(typeof(INobody))]
        public class DeskHub : Hub
        {
            public Task<Note?> Latest(bool none) => Task.FromResult(none ? null : new Note("n"));
            public ValueTask<string?> Title(bool none) => ValueTask.FromResult(none ? null : "t");
            public Task<int?> Count(bool none) => Task.FromResult<int?>(none ? null : 3);
            public int? Direct(bool none) => none ? null : 4;
            public Task<List<Note?>?> Notes(bool none) => Task.FromResult<List<Note?>?>(none ? null : [null, new Note("l")]);
            public Task<Note> Always() => Task.FromResult(new Note("a"));
            public Task<int> Number() => Task.FromResult(5);
        }

        public interface INobody { }
        """;

    /// <summary>#69: a method that hides one of a base hub with <c>new</c>.</summary>
    public const string Hiding = Prelude + """
        public static class Startup
        {
            public static void Configure(IServiceCollection services) => services.AddSignalR();
            public static void Map(WebApplication app) => app.MapHub<HidingHub>("/hubs/hiding");
        }

        public abstract class PlainBase : Hub
        {
            public Task<string> Hidden() => Task.FromResult("base hidden");
        }

        public class HidingHub : PlainBase
        {
            public new Task<string> Hidden() => Task.FromResult("derived hidden");
            public Task<int> Ping() => Task.FromResult(1);
        }
        """;

    /// <summary>The payloads of <see cref="HubJson"/> and <see cref="HubsOnlyJson"/>.</summary>
    private const string OrderPayloads = """
        public enum OrderState { Placed, Shipped }

        public record OrderStatus([property: ClientRename("Reference")] string OrderId, OrderState State, string? Note);

        public interface IOrderEvents
        {
            Task StatusChanged(OrderStatus status);
        }

        public class OrdersHub : Hub<IOrderEvents>
        {
            public Task Subscribe() => Clients.Caller.StatusChanged(new OrderStatus("o-1", OrderState.Shipped, null));
            public OrderStatus Echo(OrderStatus status) => status;
        }
        """;

    /// <summary>
    /// #62: hubs with JSON options of their own (snake_case, string enums, nulls left out),
    /// next to controllers with the defaults, and a type only the controllers use.
    /// </summary>
    public const string HubJson = Prelude + """
        using System.Text.Json;
        using System.Text.Json.Serialization;
        using Microsoft.AspNetCore.Mvc;

        public static class Startup
        {
            public static void Configure(IServiceCollection services)
            {
                services.AddControllers();
                services.AddSignalR().AddJsonProtocol(o =>
                {
                    o.PayloadSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower;
                    o.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter());
                    o.PayloadSerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
                });
            }

            public static void Map(WebApplication app) => app.MapHub<OrdersHub>("/hubs/orders");
        }

        public enum Priority { Low, VeryHigh }

        public record Ticket(string TicketId, Priority Priority);

        [ApiController, Route("tickets")]
        public class TicketsController : ControllerBase
        {
            [HttpGet] public ActionResult<Ticket> Get() => new Ticket("t-1", Priority.VeryHigh);
        }

        """ + OrderPayloads;

    /// <summary>
    /// #238: a naming policy of the backend's own that SignWeave cannot evaluate (<c>SW1003</c>)
    /// and that writes PascalCase, for controllers and hubs alike, properties and enum members;
    /// <c>serialization.*.propertyNaming: PascalCase</c> says so. Some members are declared in
    /// another case, which the policy changes.
    /// </summary>
    public const string PascalCase = Prelude + """
        using System.Text.Json;
        using System.Text.Json.Serialization;
        using Microsoft.AspNetCore.Mvc;

        public sealed class UpperFirst : JsonNamingPolicy
        {
            public override string ConvertName(string name) => name.Length == 0 ? name : char.ToUpperInvariant(name[0]) + name[1..];
        }

        public static class Startup
        {
            public static void Configure(IServiceCollection services)
            {
                services.AddControllers().AddJsonOptions(o =>
                {
                    o.JsonSerializerOptions.PropertyNamingPolicy = new UpperFirst();
                    o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter(new UpperFirst()));
                });
                services.AddSignalR().AddJsonProtocol(o =>
                {
                    o.PayloadSerializerOptions.PropertyNamingPolicy = new UpperFirst();
                    o.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter(new UpperFirst()));
                });
            }

            public static void Map(WebApplication app) => app.MapHub<NotesHub>("/hubs/notes");
        }

        public enum Mood { calm, Busy }

        public record Note(string id, string Title, Mood mood, Mood Other);

        [ApiController, Route("api/notes")]
        public class NotesController : ControllerBase
        {
            [HttpPost] public Note Echo(Note note) => note;
        }

        public interface INoteEvents
        {
            Task Noted(Note note);
        }

        public class NotesHub : Hub<INoteEvents>
        {
            public Task Announce() => Clients.Caller.Noted(new Note("n-1", "first", Mood.calm, Mood.Busy));
            public Note Echo(Note note) => note;
        }
        """;

    /// <summary>
    /// #236: a <c>[Flags]</c> enum under a string converter with a naming policy, one member with
    /// a name of its own and no member for 0, in a body, a path, a query and a hub's payloads.
    /// The serializer writes a combination as its names joined by ", " and a value no name
    /// stands for as its number.
    /// </summary>
    public const string StringFlags = Prelude + """
        using System.Text.Json;
        using System.Text.Json.Serialization;
        using Microsoft.AspNetCore.Mvc;

        public static class Startup
        {
            public static void Configure(IServiceCollection services)
            {
                services.AddControllers().AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase)));
                services.AddSignalR().AddJsonProtocol(o => o.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase)));
            }

            public static void Map(WebApplication app) => app.MapHub<GrantsHub>("/hubs/grants");
        }

        [Flags] public enum Access { Read = 1, [JsonStringEnumMemberName("may-write")] Write = 2, RunAll = 4 }

        public record Grant(Access Access, Access? Maybe);

        [ApiController, Route("api/grants")]
        public class GrantsController : ControllerBase
        {
            [HttpPost] public Grant Echo(Grant grant) => grant;
            [HttpGet("odd")] public Grant Odd() => new((Access)9, (Access)0);
            [HttpGet("{access}")] public string[] ByPath(Access access) => [$"{access}"];
            [HttpGet] public string[] ByQuery([FromQuery] Access access) => [$"{access}"];
        }

        public interface IGrantEvents
        {
            Task Granted(Grant grant);
        }

        public class GrantsHub : Hub<IGrantEvents>
        {
            public Task Announce() => Clients.Caller.Granted(new Grant(Access.Read | Access.RunAll, (Access)8));
            public Grant Echo(Grant grant) => grant;
        }
        """;

    /// <summary>
    /// #252: hub methods whose parameters SignalR may take from the container: a registered
    /// interface, a registered class, a keyed service, an interface nothing registers, a
    /// <c>CancellationToken</c>; and, with <paramref name="hubOptions"/>, the hubs' options, e.g.
    /// <c>o.DisableImplicitFromServicesParameters = true</c>. <paramref name="keyed"/> says whether
    /// the hub has the method with the keyed service.
    /// </summary>
    public static string InjectedServices(string hubOptions = "", bool keyed = true) => Prelude + $$"""
        using System.Runtime.CompilerServices;
        using Microsoft.AspNetCore.Mvc;

        public interface IClock { string Now(); }
        public sealed class Clock : IClock { public string Now() => "now"; }
        public sealed class Counter { public int Count => 1; }
        public sealed class Named { public string Name { get; set; } = "keyed"; }
        public interface IStray { }

        public static class Startup
        {
            public static void Configure(IServiceCollection services)
            {
                services.AddSignalR({{(hubOptions.Length == 0 ? "" : "o => { " + hubOptions + "; }")}});
                services.AddSingleton<IClock, Clock>();
                services.AddSingleton<Counter>();
                services.AddKeyedSingleton("k", new Named());
            }

            public static void Map(WebApplication app) => app.MapHub<ToolsHub>("/hubs/tools");
        }

        public interface IToolEvents { }

        public class ToolsHub : Hub<IToolEvents>
        {
            public string Run(string a, IClock clock) => a + " " + clock.Now();
            public string Count(string a, Counter counter) => a + " " + counter.Count;
            {{(keyed ? "public string ByKey(string a, [FromKeyedServices(\"k\")] Named named) => a + \" \" + named.Name;" : "")}}
            public string Marked(string a, [FromServices] IClock clock) => a + " " + clock.Now();
            public string Stray(string a, IStray stray) => a;
            public async IAsyncEnumerable<string> Ticks(string a, [EnumeratorCancellation] CancellationToken ct)
            {
                await Task.Yield();
                yield return a + " " + ct.CanBeCanceled;
            }
        }
        """;

    /// <summary>
    /// #252: two hubs with a registered service as a parameter, and the switch
    /// <c>DisableImplicitFromServicesParameters</c> set for all hubs (<paramref name="global"/>,
    /// e.g. <c>AddSignalR(o =&gt; …)</c>) and for one (<paramref name="perHub"/>, with
    /// <c>AddHubOptions&lt;ToolsHub&gt;</c>): <c>null</c> for not set. An unregistered interface
    /// parameter, which stays an argument, is in both.
    /// </summary>
    public static string PerHubSwitch(bool? global, bool? perHub, string configureGlobal = "AddSignalR") => Prelude + $$"""
        public interface IClock { string Now(); }
        public sealed class Clock : IClock { public string Now() => "now"; }
        public interface IUnregistered { }

        public static class Startup
        {
            public static void Configure(IServiceCollection services)
            {
                {{(global is { } g && configureGlobal == "Configure" ? $"services.Configure<HubOptions>(o => o.DisableImplicitFromServicesParameters = {g.ToString().ToLowerInvariant()});" : "")}}
                services.AddSignalR({{(global is { } h && configureGlobal == "AddSignalR" ? $"o => o.DisableImplicitFromServicesParameters = {h.ToString().ToLowerInvariant()}" : "")}})
                    {{(perHub is { } p ? $".AddHubOptions<ToolsHub>(o => o.DisableImplicitFromServicesParameters = {p.ToString().ToLowerInvariant()})" : "")}};
                services.AddSingleton<IClock, Clock>();
            }

            public static void Map(WebApplication app)
            {
                app.MapHub<ToolsHub>("/hubs/tools");
                app.MapHub<OtherHub>("/hubs/other");
            }
        }

        public interface INone { }

        public class ToolsHub : Hub<INone>
        {
            public string Run(string a, IClock clock) => a + " " + clock.Now();
            public string Unreg(string a, IUnregistered x) => a + " " + (x is null ? "null" : "x");
        }

        public class OtherHub : Hub<INone>
        {
            public string Run(string a, IClock clock) => a + " " + clock.Now();
        }
        """;

    /// <summary>
    /// #67: a polymorphic hierarchy whose variant is polymorphic itself, with a discriminator
    /// property of its own and a value of its own; reached through the fields of a payload, and
    /// as a hub method's result and an event's parameter, which SignalR writes by the value's
    /// runtime type.
    /// </summary>
    public const string NestedPolymorphism = Prelude + """
        using System.Text.Json.Serialization;

        public static class Startup
        {
            public static void Configure(IServiceCollection services) => services.AddSignalR();
            public static void Map(WebApplication app) => app.MapHub<ShapesHub>("/hubs/shapes");
        }

        [JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
        [JsonDerivedType(typeof(Mid), "mid")]
        [JsonDerivedType(typeof(Leaf), "leaf")]
        public abstract record Base(int A);

        [JsonPolymorphic(TypeDiscriminatorPropertyName = "sub")]
        [JsonDerivedType(typeof(Leaf), "leaf")]
        public record Mid(int A, int M) : Base(A);

        public sealed record Leaf(int A, int M, int L) : Mid(A, M);

        public record Holder(Base Item, Mid Middle, IReadOnlyList<Base> Items);

        public interface IShapesClient
        {
            Task Pushed(Base value);
            Task Held(Holder holder);
        }

        public class ShapesHub : Hub<IShapesClient>
        {
            public Holder Get() => new(new Leaf(1, 2, 3), new Mid(4, 5), [new Mid(6, 7), new Leaf(8, 9, 10)]);
            public Holder Echo(Holder holder) => holder;
            public Base Top() => new Leaf(1, 2, 3);
            public string Read(Base value) => value.ToString();
        }
        """;

    /// <summary>The token scheme of <see cref="Authorized"/> and <see cref="FallbackAuthorized"/>: a bearer token <c>name</c> or <c>name:role,role</c>.</summary>
    private const string TokenScheme = """
        using System.Security.Claims;
        using System.Text.Encodings.Web;
        using Microsoft.AspNetCore.Authentication;
        using Microsoft.AspNetCore.Authorization;
        using Microsoft.Extensions.Logging;
        using Microsoft.Extensions.Options;

        public sealed class TokenAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
            : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
        {
            protected override Task<AuthenticateResult> HandleAuthenticateAsync()
            {
                // SignalR sends the token as a header, and in the query where a browser cannot set one.
                var header = Request.Headers.Authorization.ToString();
                var token = header.StartsWith("Bearer ", StringComparison.Ordinal) ? header["Bearer ".Length..] : Request.Query["access_token"].ToString();
                if (token.Length == 0)
                    return Task.FromResult(AuthenticateResult.NoResult());

                var parts = token.Split(':');
                var claims = new List<Claim> { new(ClaimTypes.Name, parts[0]) };
                if (parts.Length > 1)
                    claims.AddRange(parts[1].Split(',').Select(role => new Claim(ClaimTypes.Role, role)));
                return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(claims, "Token")), "Token")));
            }
        }

        """;

    /// <summary>
    /// #46: <c>[Authorize]</c> on a hub and on hub methods, <c>[AllowAnonymous]</c> on a method of
    /// an authorized hub, and a hub without either.
    /// </summary>
    public const string Authorized = Prelude + TokenScheme + """
        public static class Startup
        {
            public static void Configure(IServiceCollection services)
            {
                services.AddAuthentication("Token").AddScheme<AuthenticationSchemeOptions, TokenAuthentication>("Token", null);
                services.AddAuthorization(o => o.AddPolicy("Editors", p => p.RequireRole("editor")));
                services.AddSignalR();
            }

            public static void Map(WebApplication app)
            {
                app.MapHub<SecureHub>("/hubs/secure");
                app.MapHub<OpenHub>("/hubs/open");
                app.MapHub<AdminHub>("/hubs/admin");
            }
        }

        public interface ISecureEvents
        {
            Task Notice(string text);
        }

        [Authorize]
        public class SecureHub : Hub<ISecureEvents>
        {
            public string Who() => Context.User?.Identity?.Name ?? "nobody";
            [Authorize(Roles = "admin")] public string Admin() => "admin";
            [Authorize(Policy = "Editors")] public string Edit() => "edit";
            [AllowAnonymous] public string Open() => "open";
        }

        [HubReceiver(typeof(ISecureEvents))]
        public class OpenHub : Hub
        {
            public string Ping() => "pong";
            [Authorize] public string Secret() => "secret";
        }

        [Authorize(Roles = "admin")]
        [HubReceiver(typeof(ISecureEvents))]
        public class AdminHub : Hub
        {
            public string Ping() => "pong";
            [AllowAnonymous] public string Open() => "open";
        }
        """;

    /// <summary>#46: a fallback policy that requires an authenticated user, and a hub without attributes.</summary>
    public const string FallbackAuthorized = Prelude + TokenScheme + """
        public static class Startup
        {
            public static void Configure(IServiceCollection services)
            {
                services.AddAuthentication("Token").AddScheme<AuthenticationSchemeOptions, TokenAuthentication>("Token", null);
                services.AddAuthorization(o => o.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
                services.AddSignalR();
            }

            public static void Map(WebApplication app) => app.MapHub<PlainHub>("/hubs/plain");
        }

        public interface IPlainEvents
        {
            Task Notice(string text);
        }

        public class PlainHub : Hub<IPlainEvents>
        {
            public string Ping() => "pong";
            [AllowAnonymous] public string Open() => "open";
        }
        """;

    /// <summary>
    /// #88: REST and hubs behind one token, for the TypeScript family's entry point. The hub is
    /// mapped away from <c>/hubs/{name}</c>, so a client that finds it uses the path read from
    /// <c>MapHub</c>; <c>Stats</c> counts the connections the hub has seen and echoes a header.
    /// </summary>
    public const string Entry = Prelude + "using Microsoft.AspNetCore.Mvc;\n" + TokenScheme + """
        public static class Startup
        {
            public static void Configure(IServiceCollection services)
            {
                services.AddAuthentication("Token").AddScheme<AuthenticationSchemeOptions, TokenAuthentication>("Token", null);
                services.AddAuthorization();
                services.AddSignalR();
            }

            public static void Map(WebApplication app) => app.MapHub<SecureHub>("/live/secure");
        }

        public static class Counter
        {
            public static int Connections;
        }

        public interface ISecureEvents
        {
            Task Notice(string text);
        }

        [Authorize]
        public class SecureHub : Hub<ISecureEvents>
        {
            public override Task OnConnectedAsync()
            {
                Interlocked.Increment(ref Counter.Connections);
                return base.OnConnectedAsync();
            }

            public string Who() => Context.User?.Identity?.Name ?? "nobody";
            public Task Echo(string text) => Clients.Caller.Notice(text);
        }

        [ApiController, Route("me"), Authorize]
        public class MeController : ControllerBase
        {
            [HttpGet] public ActionResult<string> Get() => User.Identity?.Name ?? "nobody";
        }

        [ApiController, Route("stats")]
        public class StatsController : ControllerBase
        {
            [HttpGet("connections")] public int Connections() => Counter.Connections;
            [HttpGet("trace")] public string Trace() => Request.Headers["X-Trace"].ToString() + "|" + Request.Headers.Authorization.ToString();
        }
        """;

    /// <summary>#88: <see cref="Entry"/> with a hub path no generator can read (a <c>static readonly</c> field, SW3007).</summary>
    public static readonly string EntryUnreadablePath = Entry
        .Replace("app.MapHub<SecureHub>(\"/live/secure\")", "app.MapHub<SecureHub>(Paths.Secure)", StringComparison.Ordinal)
        + """

        public static class Paths
        {
            public static readonly string Secure = "/live/secure";
        }
        """;

    /// <summary>#67: a flat polymorphic hierarchy as a hub method's parameter and result.</summary>
    public const string FlatPolymorphism = Prelude + """
        using System.Text.Json.Serialization;

        public static class Startup
        {
            public static void Configure(IServiceCollection services) => services.AddSignalR();
            public static void Map(WebApplication app) => app.MapHub<ZooHub>("/hubs/zoo");
        }

        [JsonPolymorphic]
        [JsonDerivedType(typeof(Dog), "dog")]
        [JsonDerivedType(typeof(Cat), "cat")]
        public abstract record Animal(string Name);

        public sealed record Dog(string Name, bool Barks) : Animal(Name);

        public sealed record Cat(string Name, int Lives) : Animal(Name);

        public interface INone { }

        [HubReceiver(typeof(INone))]
        public class ZooHub : Hub
        {
            public Animal EchoAnimal(Animal animal) => animal;
            public string Describe(Animal animal, IReadOnlyList<Animal> others) => $"{animal} + {others.Count}";
        }
        """;

    /// <summary>#62: a backend with hubs and without controllers, on the framework's defaults.</summary>
    public const string HubsOnlyJson = Prelude + """
        public static class Startup
        {
            public static void Configure(IServiceCollection services) => services.AddSignalR();
            public static void Map(WebApplication app) => app.MapHub<OrdersHub>("/hubs/orders");
        }

        """ + OrderPayloads;
}
