using System.Text.Json;
using Microsoft.AspNetCore.SignalR.Client;
using System.Text.Json.Serialization;
using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #67, the premise: what the real System.Text.Json writes and reads for a polymorphic hierarchy
/// whose variant is polymorphic itself, and around it. No generated client is involved.
/// </summary>
[Collection(AloneCollection.Name)]
public sealed class NestedPolymorphismPremiseTests
{
    // Two levels, each with a discriminator property of its own.
    [JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
    [JsonDerivedType(typeof(Mid), "mid")]
    [JsonDerivedType(typeof(Leaf), "leaf")]
    public abstract record Base(int A);

    [JsonPolymorphic(TypeDiscriminatorPropertyName = "sub")]
    [JsonDerivedType(typeof(Leaf), "leaf")]
    public record Mid(int A, int M) : Base(A);

    public sealed record Leaf(int A, int M, int L) : Mid(A, M);

    public sealed record Other(int A) : Base(A);

    // Two levels with the same property name; the outer level does not list the leaf.
    [JsonPolymorphic]
    [JsonDerivedType(typeof(Mid2), "mid")]
    public abstract record Base2(int A);

    [JsonPolymorphic]
    [JsonDerivedType(typeof(Leaf2), "leaf")]
    public record Mid2(int A, int M) : Base2(A);

    public sealed record Leaf2(int A, int M, int L) : Mid2(A, M);

    // An unknown derived type falls back to the nearest listed ancestor; an unknown discriminator is ignored.
    [JsonPolymorphic(UnknownDerivedTypeHandling = JsonUnknownDerivedTypeHandling.FallBackToNearestAncestor, IgnoreUnrecognizedTypeDiscriminators = true)]
    [JsonDerivedType(typeof(Mid3), "mid")]
    public record Base3(int A);

    [JsonPolymorphic]
    [JsonDerivedType(typeof(Leaf3), "leaf")]
    public record Mid3(int A, int M) : Base3(A);

    public sealed record Leaf3(int A, int M, int L) : Mid3(A, M);

    public sealed record Other3(int A) : Base3(A);

    // An interface as the declared base.
    [JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
    [JsonDerivedType(typeof(Dog), "dog")]
    public interface IAnimal;

    public sealed record Dog(string Name) : IAnimal;

    // A base whose discriminator is the name of one of its properties.
    [JsonPolymorphic(TypeDiscriminatorPropertyName = "a")]
    [JsonDerivedType(typeof(Clash), "clash")]
    public abstract record Clashing(int A);

    public sealed record Clash(int A) : Clashing(A);

    public sealed record Holder(Base Item, Mid Middle);

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private static string Write<T>(T value, JsonSerializerOptions? options = null)
    {
        try
        {
            return JsonSerializer.Serialize(value, options ?? Web);
        }
        catch (Exception e) when (e is NotSupportedException or InvalidOperationException)
        {
            return e.GetType().Name;
        }
    }

    private static string Read<T>(string json, JsonSerializerOptions? options = null)
    {
        try
        {
            return $"{JsonSerializer.Deserialize<T>(json, options ?? Web)}";
        }
        catch (Exception e) when (e is NotSupportedException or InvalidOperationException or JsonException)
        {
            return e.GetType().Name;
        }
    }

    /// <summary>
    /// Each declared base writes its own discriminator, and a variant with its own fields, also
    /// a variant that is polymorphic itself; a base that is not abstract is a value of its own,
    /// without a discriminator; reading takes the declared base's discriminator only. A type the
    /// base does not list fails unless the base falls back. An interface is a base like a class.
    /// A discriminator named like a property is refused.
    /// </summary>
    [Fact]
    public void What_The_Serializer_Writes_And_Reads()
    {
        var lines = new List<string>
        {
            "Base<-Mid " + Write<Base>(new Mid(1, 2)),
            "Base<-Leaf " + Write<Base>(new Leaf(1, 2, 3)),
            "Mid<-Leaf " + Write<Mid>(new Leaf(1, 2, 3)),
            "Mid<-Mid " + Write<Mid>(new Mid(1, 2)),
            "Leaf<-Leaf " + Write<Leaf>(new Leaf(1, 2, 3)),
            "object<-Leaf " + Write<object>(new Leaf(1, 2, 3)),
            "object<-Mid " + Write<object>(new Mid(1, 2)),
            "object<-Other " + Write<object>(new Other(1)),
            "Base3<-Leaf3 " + Write<Base3>(new Leaf3(1, 2, 3)),
            "Base3<-Other3 " + Write<Base3>(new Other3(1)),
            "read Base3 zzz " + Read<Base3>("""{"$type":"zzz","a":1}"""),
            "Base<-Other " + Write<Base>(new Other(1)),
            "Holder " + Write(new Holder(new Leaf(1, 2, 3), new Leaf(4, 5, 6))),
            "Holder2 " + Write(new Holder(new Mid(1, 2), new Mid(4, 5))),
            "read Base kind=mid " + Read<Base>("""{"kind":"mid","a":1,"m":2}"""),
            "read Base kind=leaf " + Read<Base>("""{"kind":"leaf","a":1,"m":2,"l":3}"""),
            "read Base kind=leaf sub=leaf " + Read<Base>("""{"kind":"leaf","sub":"leaf","a":1,"m":2,"l":3}"""),
            "read Base kind=mid sub=leaf " + Read<Base>("""{"kind":"mid","sub":"leaf","a":1,"m":2,"l":3}"""),
            "read Base no kind " + Read<Base>("""{"a":1}"""),
            "read Base kind=zzz " + Read<Base>("""{"kind":"zzz","a":1}"""),
            "read Mid sub=leaf " + Read<Mid>("""{"sub":"leaf","a":1,"m":2,"l":3}"""),
            "read Mid none " + Read<Mid>("""{"a":1,"m":2}"""),
            "read Mid kind=leaf " + Read<Mid>("""{"kind":"leaf","a":1,"m":2,"l":3}"""),
            "Base2<-Mid2 " + Write<Base2>(new Mid2(1, 2)),
            "Base2<-Leaf2 " + Write<Base2>(new Leaf2(1, 2, 3)),
            "Mid2<-Leaf2 " + Write<Mid2>(new Leaf2(1, 2, 3)),
            "read Base2 $type=leaf " + Read<Base2>("""{"$type":"leaf","a":1,"m":2,"l":3}"""),
            "read Base2 $type=mid " + Read<Base2>("""{"$type":"mid","a":1,"m":2}"""),
            "IAnimal<-Dog " + Write<IAnimal>(new Dog("rex")),
            "read IAnimal " + Read<IAnimal>("""{"type":"dog","name":"rex"}"""),
            "Clashing<-Clash " + Write<Clashing>(new Clash(1)),
        };
        Assert.Equal(
            [
                """Base<-Mid {"kind":"mid","m":2,"a":1}""",
                """Base<-Leaf {"kind":"leaf","l":3,"m":2,"a":1}""",
                """Mid<-Leaf {"sub":"leaf","l":3,"m":2,"a":1}""",
                """Mid<-Mid {"m":2,"a":1}""",
                """Leaf<-Leaf {"l":3,"m":2,"a":1}""",
                """object<-Leaf {"sub":"leaf","l":3,"m":2,"a":1}""",
                """object<-Mid {"m":2,"a":1}""",
                """object<-Other NotSupportedException""",
                """Base3<-Leaf3 {"$type":"mid","m":2,"a":1}""",
                """Base3<-Other3 {"a":1}""",
                """read Base3 zzz Base3 { A = 1 }""",
                """Base<-Other NotSupportedException""",
                """Holder {"item":{"kind":"leaf","l":3,"m":2,"a":1},"middle":{"sub":"leaf","l":6,"m":5,"a":4}}""",
                """Holder2 {"item":{"kind":"mid","m":2,"a":1},"middle":{"m":5,"a":4}}""",
                """read Base kind=mid Mid { A = 1, M = 2 }""",
                """read Base kind=leaf Leaf { A = 1, M = 2, L = 3 }""",
                """read Base kind=leaf sub=leaf Leaf { A = 1, M = 2, L = 3 }""",
                """read Base kind=mid sub=leaf Mid { A = 1, M = 2 }""",
                """read Base no kind NotSupportedException""",
                """read Base kind=zzz JsonException""",
                """read Mid sub=leaf Leaf { A = 1, M = 2, L = 3 }""",
                """read Mid none Mid { A = 1, M = 2 }""",
                """read Mid kind=leaf Mid { A = 1, M = 2 }""",
                """Base2<-Mid2 {"$type":"mid","m":2,"a":1}""",
                """Base2<-Leaf2 NotSupportedException""",
                """Mid2<-Leaf2 {"$type":"leaf","l":3,"m":2,"a":1}""",
                """read Base2 $type=leaf JsonException""",
                """read Base2 $type=mid Mid2 { A = 1, M = 2 }""",
                """IAnimal<-Dog {"type":"dog","name":"rex"}""",
                """read IAnimal Dog { Name = rex }""",
                """Clashing<-Clash InvalidOperationException""",
            ],
            lines);
    }

    /// <summary>
    /// A controller writes a result with its declared type, and a member of a hub payload is a
    /// declared type too. A hub writes its results and the arguments of its events with their
    /// runtime type: the nearest polymorphic type at or above it decides, so a <c>Base</c> that
    /// is a <c>Leaf</c> has <c>Mid</c>'s discriminator, and a <c>Mid</c> none. It reads its
    /// parameters with their declared type, as a controller does.
    /// </summary>
    [Fact(Timeout = 60_000)]
    public async Task A_Hub_Writes_By_The_Runtime_Type_And_Reads_By_The_Declared_One()
    {
        const string source = """
            using System.Text.Json.Serialization;
            using Microsoft.AspNetCore.Builder;
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.AspNetCore.SignalR;
            using Microsoft.Extensions.DependencyInjection;

            namespace Backend;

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

            [JsonPolymorphic]
            [JsonDerivedType(typeof(Circle), "circle")]
            public abstract record Figure(int A);

            public sealed record Circle(int A, int R) : Figure(A);

            public interface IShapesClient
            {
                Task Figured(Figure figure);
                Task Based(Base value);
            }

            public class ShapesHub : Hub<IShapesClient>
            {
                public Figure Circle() => new Circle(1, 2);
                public Task SendCircle() => Clients.Caller.Figured(new Circle(1, 2));
                public Task SendLeaf() => Clients.Caller.Based(new Leaf(1, 2, 3));
                public Task SendMid() => Clients.Caller.Based(new Mid(1, 2));
                public Base Leaf() => new Leaf(1, 2, 3);
                public Mid MidLeaf() => new Leaf(1, 2, 3);
                public Mid Mid() => new Mid(1, 2);
                public string Read(Base value) => value.ToString();
            }

            [ApiController, Route("shapes")]
            public class ShapesController : ControllerBase
            {
                [HttpGet("leaf")] public ActionResult<Base> Leaf() => new Leaf(1, 2, 3);
                [HttpGet("mid-leaf")] public ActionResult<Mid> MidLeaf() => new Leaf(1, 2, 3);
                [HttpGet("mid")] public ActionResult<Mid> Mid() => new Mid(1, 2);
                [HttpGet("plain")] public Base Plain() => new Leaf(1, 2, 3);
                [HttpPost] public string Read(Base value) => value.ToString();
            }
            """;
        await using var backend = await InlineBackend.HostAsync(source, listen: true);
        await using var connection = await InlineHubClient.ConnectAsync(backend, "hubs/shapes");
        var events = new System.Collections.Concurrent.ConcurrentQueue<string>();
        connection.On<JsonElement>("Figured", e => events.Enqueue("event Figured " + e.GetRawText()));
        connection.On<JsonElement>("Based", e => events.Enqueue("event Based " + e.GetRawText()));
        await connection.InvokeAsync("SendCircle");
        await connection.InvokeAsync("SendLeaf");
        await connection.InvokeAsync("SendMid");
        await Task.Delay(500);
        var lines = new List<string>
        {
            "hub Figure<-Circle " + (await connection.InvokeAsync<JsonElement>("Circle")).GetRawText(),
            "hub Base<-Leaf " + (await connection.InvokeAsync<JsonElement>("Leaf")).GetRawText(),
            "hub Mid<-Leaf " + (await connection.InvokeAsync<JsonElement>("MidLeaf")).GetRawText(),
            "hub Mid<-Mid " + (await connection.InvokeAsync<JsonElement>("Mid")).GetRawText(),
            "hub read " + await InlineHubClient.InvokeAsync<string>(connection, "Read", JsonDocument.Parse("""{"kind":"leaf","a":1,"m":2,"l":3}""").RootElement),
            "rest Base<-Leaf " + await backend.GetAsync("shapes/leaf"),
            "rest Mid<-Leaf " + await backend.GetAsync("shapes/mid-leaf"),
            "rest Mid<-Mid " + await backend.GetAsync("shapes/mid"),
            "rest plain " + await backend.GetAsync("shapes/plain"),
            "rest read " + await backend.SendAsync("POST", "shapes", """{"kind":"leaf","a":1,"m":2,"l":3}"""),
        };
        lines.AddRange(events);
        Assert.Equal(
            [
                """hub Figure<-Circle {"$type":"circle","r":2,"a":1}""",
                """hub Base<-Leaf {"sub":"leaf","l":3,"m":2,"a":1}""",
                """hub Mid<-Leaf {"sub":"leaf","l":3,"m":2,"a":1}""",
                """hub Mid<-Mid {"m":2,"a":1}""",
                """hub read Leaf { A = 1, M = 2, L = 3 }""",
                """rest Base<-Leaf 200 {"kind":"leaf","l":3,"m":2,"a":1}""",
                """rest Mid<-Leaf 200 {"sub":"leaf","l":3,"m":2,"a":1}""",
                """rest Mid<-Mid 200 {"m":2,"a":1}""",
                """rest plain 200 {"kind":"leaf","l":3,"m":2,"a":1}""",
                """rest read 200 Leaf { A = 1, M = 2, L = 3 }""",
                """event Figured {"$type":"circle","r":2,"a":1}""",
                """event Based {"sub":"leaf","l":3,"m":2,"a":1}""",
                """event Based {"m":2,"a":1}""",
            ],
            lines);
    }
}
