using System.Text.Json;
using System.Text.Json.Serialization;
using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #293, ADR 0042: <c>[JsonDerivedType]</c> without <c>[JsonPolymorphic]</c> makes a type
/// polymorphic, with <c>$type</c>. A discriminator is a string, a number, or none. The premise
/// pins what the real serializer does; the round trip runs the generated client against a
/// hosted backend.
/// </summary>
public sealed class DerivedTypeRoundTripTests
{
    // The premise: no [JsonPolymorphic], one discriminator of each kind.
    [JsonDerivedType(typeof(Cat), "cat")]
    [JsonDerivedType(typeof(Dog), 2)]
    [JsonDerivedType(typeof(Car))]
    public class Animal { public string Name { get; set; } = ""; }

    public sealed class Cat : Animal { public int Lives { get; set; } }

    public sealed class Dog : Animal { public bool Good { get; set; } }

    public sealed class Car : Animal { public int Wheels { get; set; } }

    public sealed class Other : Animal;

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private static string Write<T>(T value)
    {
        try
        {
            return JsonSerializer.Serialize(value, Web);
        }
        catch (NotSupportedException e)
        {
            return e.GetType().Name;
        }
    }

    private static string Read(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<Animal>(json, Web)!.GetType().Name;
        }
        catch (JsonException e)
        {
            return e.GetType().Name;
        }
    }

    [Fact]
    public void What_The_Serializer_Writes_And_Reads()
    {
        var lines = new[]
        {
            "Cat " + Write<Animal>(new Cat { Name = "a", Lives = 9 }),
            "Dog " + Write<Animal>(new Dog { Name = "b", Good = true }),
            "Car " + Write<Animal>(new Car { Name = "c", Wheels = 4 }),
            "Animal " + Write(new Animal { Name = "d" }),
            "Other " + Write<Animal>(new Other()),
            "read cat " + Read("""{"$type":"cat","lives":9}"""),
            "read 2 " + Read("""{"$type":2,"good":true}"""),
            "read \"2\" " + Read("""{"$type":"2","good":true}"""),
            "read car " + Read("""{"wheels":4}"""),
        };

        Assert.Equal(
            [
                """Cat {"$type":"cat","lives":9,"name":"a"}""",
                """Dog {"$type":2,"good":true,"name":"b"}""",
                """Car {"wheels":4,"name":"c"}""",
                """Animal {"name":"d"}""",
                "Other NotSupportedException",
                "read cat Cat",
                "read 2 Dog",
                "read \"2\" JsonException",
                "read car Animal",
            ],
            lines);
    }

    internal const string Backend = """
        using System.Text.Json.Serialization;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.Extensions.DependencyInjection;

        namespace Backend;

        public static class Startup
        {
            public static void Configure(IServiceCollection services) => services.AddControllers();
        }

        [JsonDerivedType(typeof(Cat), "cat")]
        [JsonDerivedType(typeof(Dog), 2)]
        [JsonDerivedType(typeof(Car))]
        public class Animal { public string Name { get; set; } = ""; }
        public sealed class Cat : Animal { public int Lives { get; set; } }
        public sealed class Dog : Animal { public bool Good { get; set; } }
        public sealed class Car : Animal { public int Wheels { get; set; } }

        [JsonDerivedType(typeof(Square), 1)]
        [JsonDerivedType(typeof(Round))]
        public abstract class Shape { public int Size { get; set; } }
        public sealed class Square : Shape;
        public sealed class Round : Shape { public int Radius { get; set; } }

        [ApiController, Route("api/animals")]
        public class AnimalsController : ControllerBase
        {
            [HttpGet] public Animal[] List() =>
                [new Cat { Name = "a", Lives = 9 }, new Dog { Name = "b", Good = true }, new Car { Name = "c", Wheels = 4 }, new Animal { Name = "d" }];

            [HttpPost] public string[] Echo(Animal[] animals) => animals.Select(a => a switch
            {
                Cat c => $"Cat {c.Name} {c.Lives}",
                Dog d => $"Dog {d.Name} {d.Good}",
                Car c => $"Car {c.Name} {c.Wheels}",
                _ => $"{a.GetType().Name} {a.Name}",
            }).ToArray();

            [HttpGet("shapes")] public Shape[] Shapes() => [new Square { Size = 1 }];
        }
        """;

    private static readonly Lazy<InlineDotNetClient> Client = new(() => InlineDotNetClient.Generate(Backend));

    [Fact]
    public void The_Records_List_Each_Kind_Of_Discriminator()
    {
        var contracts = Client.Value.Files.Single(f => f.RelativePath == "Contracts.cs").Contents;

        Assert.Contains("[global::System.Text.Json.Serialization.JsonDerivedType(typeof(Cat), \"cat\")]", contracts);
        Assert.Contains("[global::System.Text.Json.Serialization.JsonDerivedType(typeof(Dog), 2)]", contracts);
        Assert.Contains("[global::System.Text.Json.Serialization.JsonDerivedType(typeof(Car))]", contracts);
        Assert.Contains("[global::System.Text.Json.Serialization.JsonDerivedType(typeof(Square), 1)]", contracts);
    }

    [Fact]
    public void A_Base_With_A_Variant_Without_A_Discriminator_Is_Not_Abstract_And_Is_Reported()
    {
        // The serializer reads such a value as the base, which an abstract base can't be (SW4007).
        Assert.False(Client.Value.Type("Shape").IsAbstract);
        Assert.Equal(
            ["SW4007 Backend.Animal", "SW4007 Backend.Shape"],
            Client.Value.Diagnostics.Where(d => d.Code == "SW4007").Select(d => $"{d.Code} {d.Subject}").Order(StringComparer.Ordinal));
    }

    [Fact(Timeout = 30_000)]
    public async Task Each_Variant_Round_Trips_As_The_Server_Reads_It()
    {
        await using var backend = await InlineBackend.HostAsync(Backend);

        var (_, listed) = await Client.Value.ResultAsync(backend, "AnimalsClient", "ListAsync");
        var animals = ((System.Collections.IEnumerable)listed!).Cast<object>().ToArray();

        // The car has no discriminator: the client reads it as the base, as the server does.
        Assert.Equal(["Cat", "Dog", "Animal", "Animal"], animals.Select(a => a.GetType().Name));

        var echoed = await Client.Value.CallAsync(backend, "AnimalsClient", "EchoAsync", Array(animals));
        Assert.EndsWith("""→ Cat a 9,Dog b True,Animal c,Animal d""", echoed);

        // A Car the client sends is written with its fields and no discriminator, as the server
        // writes one; the server reads it as the base, as it does its own.
        var constructor = Client.Value.Type("Car").GetConstructors().Single(c => c.GetParameters().Length == 2);
        var car = constructor.Invoke(constructor.GetParameters().Select(p => p.Name == "Name" ? "e" : (object)3).ToArray());
        Assert.EndsWith("""→ Animal e""", await Client.Value.CallAsync(backend, "AnimalsClient", "EchoAsync", Array([car])));
    }

    private object Array(object[] items) => Array(Client.Value, "Animal", items);

    private static object Array(InlineDotNetClient client, string type, object[] items)
    {
        var array = System.Array.CreateInstance(client.Type(type), items.Length);
        for (var i = 0; i < items.Length; i++)
            array.SetValue(items[i], i);
        return array;
    }

    // The premise for a base that lists itself, and for a generic base: the serializer accepts
    // both. The base is written with its own discriminator and read back as the base; a value
    // of Box<int> that is an IntBox is written with the discriminator.
    [JsonDerivedType(typeof(Node), "node")]
    [JsonDerivedType(typeof(Leaf), "leaf")]
    public class Node { public int Id { get; set; } }

    public sealed class Leaf : Node { public int V { get; set; } }

    [JsonDerivedType(typeof(IntBox), "int")]
    public class Box<T> { public T? Value { get; set; } }

    public sealed class IntBox : Box<int> { public int Extra { get; set; } }

    // A non-generic base may list versions of a generic derived type; an abstract base that
    // lists itself makes the serializer refuse the type.
    [JsonDerivedType(typeof(Wrap<int>), "wi")]
    [JsonDerivedType(typeof(Wrap<string>), "ws")]
    public class Thing { public int Id { get; set; } }

    public sealed class Wrap<T> : Thing { public T? Inner { get; set; } }

    [JsonDerivedType(typeof(Abs), "abs")]
    [JsonDerivedType(typeof(AbsLeaf), "leaf")]
    public abstract class Abs { public int Id { get; set; } }

    public sealed class AbsLeaf : Abs { public int V { get; set; } }

    [Fact]
    public void What_The_Serializer_Writes_For_A_Generic_Derived_Type_And_An_Abstract_Base_That_Lists_Itself()
    {
        Assert.Equal("""{"$type":"wi","inner":5,"id":1}""", Write<Thing>(new Wrap<int> { Id = 1, Inner = 5 }));
        Assert.Equal("""{"$type":"ws","inner":"a","id":2}""", Write<Thing>(new Wrap<string> { Id = 2, Inner = "a" }));
        Assert.Equal("Wrap`1 5", JsonSerializer.Deserialize<Thing>("""{"$type":"wi","inner":5,"id":1}""", Web) is Wrap<int> w ? $"{w.GetType().Name} {w.Inner}" : "");

        // Every value of the abstract base is refused, a derived one too.
        Assert.Throws<InvalidOperationException>(() => Write<Abs>(new AbsLeaf { Id = 1, V = 2 }));
        Assert.Throws<InvalidOperationException>(() => JsonSerializer.Deserialize<Abs>("""{"$type":"leaf","id":1,"v":2}""", Web));
    }

    [Fact]
    public void What_The_Serializer_Writes_For_A_Base_That_Lists_Itself_And_For_A_Generic_Base()
    {
        var lines = new[]
        {
            "Node " + Write(new Node { Id = 1 }),
            "Leaf " + Write<Node>(new Leaf { Id = 2, V = 3 }),
            "read node " + JsonSerializer.Deserialize<Node>("""{"$type":"node","id":1}""", Web)!.GetType().Name,
            "read none " + JsonSerializer.Deserialize<Node>("""{"id":1}""", Web)!.GetType().Name,
            "IntBox " + Write<Box<int>>(new IntBox { Value = 4, Extra = 5 }),
            "Box " + Write(new Box<int> { Value = 6 }),
            "read box " + JsonSerializer.Deserialize<Box<int>>("""{"$type":"int","value":4,"extra":5}""", Web)!.GetType().Name,
        };

        Assert.Equal(
            [
                """Node {"$type":"node","id":1}""",
                """Leaf {"$type":"leaf","v":3,"id":2}""",
                "read node Node",
                "read none Node",
                """IntBox {"$type":"int","extra":5,"value":4}""",
                """Box {"value":6}""",
                "read box IntBox",
            ],
            lines);
    }

    internal const string SelfAndGenericBackend = """
        using System.Text.Json.Serialization;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.Extensions.DependencyInjection;

        namespace Backend;

        public static class Startup
        {
            public static void Configure(IServiceCollection services) => services.AddControllers();
        }

        [JsonDerivedType(typeof(Node), "node")]
        [JsonDerivedType(typeof(Leaf), "leaf")]
        public class Node { public int Id { get; set; } }
        public sealed class Leaf : Node { public int V { get; set; } }

        [JsonPolymorphic]
        [JsonDerivedType(typeof(Tree), "tree")]
        [JsonDerivedType(typeof(Branch), "branch")]
        public class Tree { public int Id { get; set; } }
        public sealed class Branch : Tree { public int V { get; set; } }

        [JsonDerivedType(typeof(IntBox), "int")]
        public class Box<T> { public required T Value { get; set; } }
        public sealed class IntBox : Box<int> { public int Extra { get; set; } }

        [JsonDerivedType(typeof(Wrap<int>), "wi")]
        [JsonDerivedType(typeof(Wrap<string>), "ws")]
        public class Thing { public int Id { get; set; } }
        public sealed class Wrap<T> : Thing { public T? Inner { get; set; } }

        [JsonDerivedType(typeof(Abs), "abs")]
        [JsonDerivedType(typeof(AbsLeaf), "leaf")]
        public abstract class Abs { public int Id { get; set; } }
        public sealed class AbsLeaf : Abs { public int V { get; set; } }

        [ApiController, Route("api/nodes")]
        public class NodesController : ControllerBase
        {
            [HttpGet] public Node[] List() => [new Node { Id = 1 }, new Leaf { Id = 2, V = 3 }];
            [HttpPost] public string[] Echo(Node[] nodes) => nodes.Select(n => n is Leaf l ? $"Leaf {l.Id} {l.V}" : $"{n.GetType().Name} {n.Id}").ToArray();
            [HttpGet("trees")] public Tree[] Trees() => [new Tree { Id = 1 }, new Branch { Id = 2, V = 3 }];
            [HttpPost("trees")] public string[] EchoTrees(Tree[] trees) => trees.Select(t => t is Branch b ? $"Branch {b.Id} {b.V}" : $"{t.GetType().Name} {t.Id}").ToArray();
            [HttpGet("box")] public Box<int> GetBox() => new IntBox { Value = 4, Extra = 5 };
            [HttpPost("box")] public string PostBox(Box<int> box) => $"{box.GetType().Name} {box.Value}";
            [HttpGet("thing")] public Thing GetThing() => new Wrap<int> { Id = 1, Inner = 5 };
            [HttpPost("thing")] public string PostThing(Thing thing) => $"{thing.GetType().Name} {thing.Id}";
            // Not called: the serializer refuses every value of the type.
            [HttpGet("abs")] public Abs[] GetAbs() => [new AbsLeaf { Id = 1, V = 2 }];
        }
        """;

    private static readonly Lazy<InlineDotNetClient> SelfAndGeneric = new(() => InlineDotNetClient.Generate(SelfAndGenericBackend));

    [Fact(Timeout = 30_000)]
    public async Task A_Base_That_Lists_Itself_Round_Trips_With_Its_Discriminator()
    {
        await using var backend = await InlineBackend.HostAsync(SelfAndGenericBackend);
        var client = SelfAndGeneric.Value;

        foreach (var (method, echo, type) in new[] { ("ListAsync", "EchoAsync", "Node"), ("TreesAsync", "EchoTreesAsync", "Tree") })
        {
            var (_, listed) = await client.ResultAsync(backend, "NodesClient", method);
            var values = ((System.Collections.IEnumerable)listed!).Cast<object>().ToArray();
            Assert.Equal([type, type == "Node" ? "Leaf" : "Branch"], values.Select(v => v.GetType().Name));

            // The generated record writes the base with its discriminator, as the server does.
            Assert.StartsWith(
                "{\"$type\":\"" + type.ToLowerInvariant() + "\"",
                JsonSerializer.Serialize(values[0], client.Type(type), Web),
                StringComparison.Ordinal);
            var echoed = await client.CallAsync(backend, "NodesClient", echo, Array(client, type, values));
            Assert.EndsWith(type == "Node" ? "→ Node 1,Leaf 2 3" : "→ Tree 1,Branch 2 3", echoed);
        }

        Assert.DoesNotContain(client.Diagnostics, d => d.Code == "SW4007");
    }

    [Fact(Timeout = 30_000)]
    public async Task A_Generic_Base_Stays_A_Plain_Record_And_Is_Reported()
    {
        await using var backend = await InlineBackend.HostAsync(SelfAndGenericBackend);
        var client = SelfAndGeneric.Value;

        Assert.Contains("SW4008 Backend.Box<T>", client.Diagnostics.Where(d => d.Code == "SW4008").Select(d => $"{d.Code} {d.Subject}"));
        Assert.DoesNotContain(client.Files, f => f.Contents.Contains("typeof(IntBox)", StringComparison.Ordinal));

        // The client reads the derived value as the base, with the base's fields.
        var box = await client.ValueAsync(backend, "NodesClient", "GetBoxAsync");
        Assert.Equal("Box`1", box!.GetType().Name);
        Assert.Equal(4, box.GetType().GetProperty("Value")!.GetValue(box));

        // It sends the base without a discriminator, which the server reads as the base.
        var sent = Activator.CreateInstance(client.Type("Box`1").MakeGenericType(typeof(int)), 6)!;
        Assert.EndsWith("→ Box`1 6", await client.CallAsync(backend, "NodesClient", "PostBoxAsync", sent));
    }

    [Fact(Timeout = 30_000)]
    public async Task A_Base_That_Lists_A_Generic_Derived_Type_Stays_A_Plain_Record_And_Is_Reported()
    {
        await using var backend = await InlineBackend.HostAsync(SelfAndGenericBackend);
        var client = SelfAndGeneric.Value;

        var warning = Assert.Single(client.Diagnostics, d => d.Code == "SW4008" && d.Subject == "Backend.Thing");
        Assert.StartsWith("[JsonDerivedType] lists the generic types 'Wrap<int>', 'Wrap<string>'.", warning.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(client.Files, f => f.Contents.Contains("typeof(Wrap", StringComparison.Ordinal));
        Assert.DoesNotContain(client.Files, f => f.Contents.Contains("record Wrap", StringComparison.Ordinal));

        // The client reads the derived value as the base, with the base's fields.
        var thing = await client.ValueAsync(backend, "NodesClient", "GetThingAsync");
        Assert.Equal("Thing", thing!.GetType().Name);
        Assert.Equal(1, thing.GetType().GetProperty("Id")!.GetValue(thing));

        // It sends the base without a discriminator, which the server reads as the base.
        Assert.EndsWith("→ Thing 6", await client.CallAsync(backend, "NodesClient", "PostThingAsync", client.Create("Thing", 6)));
    }

    [Fact]
    public void An_Abstract_Base_That_Lists_Itself_Has_No_Variant_For_Itself()
    {
        var contracts = string.Concat(SelfAndGeneric.Value.Files.Select(f => f.Contents));

        Assert.Contains("typeof(AbsLeaf), \"leaf\")", contracts, StringComparison.Ordinal);
        Assert.DoesNotContain("typeof(Abs),", contracts, StringComparison.Ordinal);
        Assert.Contains("public abstract record Abs(", contracts, StringComparison.Ordinal);
    }
}
