namespace SignWeave.Tests.Shared;

/// <summary>
/// A backend whose clients leave parts out, for the generator tests of #176: an excluded
/// controller, an excluded action, an excluded hub method, a hub method that returns a stream
/// and a header parameter no client sends (a dictionary, #240). The types only those use are not generated, and what is generated
/// has to compile without them. The sample backends exclude nothing.
/// </summary>
internal static class PrunedBackend
{
    /// <summary>The names of the types that only left-out parts use.</summary>
    public static readonly IReadOnlyList<string> PrunedTypes =
        ["LegacyOrder", "LegacyLine", "LegacyState", "AuditEntry", "AuditKind", "Trace", "Tick", "Tenant"];

    /// <summary>The names of the types the clients reference.</summary>
    public static readonly IReadOnlyList<string> KeptTypes =
        ["Order", "OrderLine", "OrderState", "Page", "Shape", "Circle", "Square", "Notice", "Channel", "Retained"];

    public const string Source = """
        using System.Collections.Generic;
        using System.Text.Json.Serialization;
        using System.Threading.Tasks;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.AspNetCore.SignalR;
        using SignWeave;

        namespace Pruned;

        public sealed record Order(int Id, OrderState State, IReadOnlyList<OrderLine> Lines);
        public sealed record OrderLine(string Sku, int Quantity);
        [JsonConverter(typeof(JsonStringEnumConverter))] public enum OrderState { Open, Closed }
        public sealed record Page<T>(IReadOnlyList<T> Items, int Total);

        [JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
        [JsonDerivedType(typeof(Circle), "circle")]
        [JsonDerivedType(typeof(Square), "square")]
        public abstract record Shape(string Name);
        public sealed record Circle(string Name, double Radius) : Shape(Name);
        public sealed record Square(string Name, double Side) : Shape(Name);

        public sealed record Notice(string Text);

        // A hub method and a header parameter that is left out use it: the REST client must not import it.
        [JsonConverter(typeof(JsonStringEnumConverter))] public enum Channel { Main, Side }

        // Only left-out parts use these.
        public sealed record LegacyOrder(int Id, LegacyState State, IReadOnlyList<LegacyLine> Lines);
        public sealed record LegacyLine(string Sku);
        [JsonConverter(typeof(JsonStringEnumConverter))] public enum LegacyState { Old, Older }
        public sealed record AuditEntry(string Who, AuditKind Kind);
        [JsonConverter(typeof(JsonStringEnumConverter))] public enum AuditKind { Read, Write }
        public sealed record Trace(string Id);
        public sealed record Tick(long At);
        [JsonConverter(typeof(JsonStringEnumConverter))] public enum Tenant { First, Second }

        // Only a left-out method uses it, but it is included explicitly.
        [ClientInclude] public sealed record Retained(int Id);

        [ApiController, Route("api/orders")]
        public sealed class OrdersController : ControllerBase
        {
            [HttpGet] public ActionResult<Page<Order>> List([FromHeader] Dictionary<string, Tenant> tenants, [FromQuery] OrderState? state) => throw null!;
            [HttpGet("{id}")] public ActionResult<Order> Get(int id, [FromHeader] Dictionary<string, Channel> channels) => throw null!;
            [HttpGet("shape")] public ActionResult<Shape> Shape() => throw null!;
            [HttpGet("audit"), ClientExclude] public ActionResult<Page<AuditEntry>> Audit() => throw null!;
        }

        [ApiController, Route("api/legacy"), ClientExclude]
        public sealed class LegacyController : ControllerBase
        {
            [HttpGet] public ActionResult<LegacyOrder> Get() => throw null!;
            [HttpPost] public ActionResult<Order> Convert(LegacyOrder order) => throw null!;
        }

        public interface IFeedClient
        {
            Task Notify(Notice notice);
        }

        public sealed class FeedHub : Hub<IFeedClient>
        {
            public Task<Order> Latest(Channel channel) => throw null!;
            [ClientExclude] public Task<Trace> Trace(Retained retained) => throw null!;
            public IAsyncEnumerable<Tick> Ticks() => throw null!;
        }

        public static class Startup
        {
            public static void Map(Microsoft.AspNetCore.Builder.WebApplication app) => app.MapHub<FeedHub>("/hubs/feed");
        }
        """;
}
