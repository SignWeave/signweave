using System.Collections;
using System.Collections.ObjectModel;
using System.Text.Json;
using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #293, ADR 0042: a class of the backend's that derives from a collection is that collection on
/// the wire, a JSON array or a JSON object; its own properties are not written. The premise pins
/// what the real serializer does; the round trip runs the generated client against a hosted backend.
/// </summary>
public sealed class CollectionClassJsonRoundTripTests
{
    public sealed class Tags : List<string> { public int Extra { get; set; } }

    public sealed class Lookup : Dictionary<string, int> { public int Extra { get; set; } }

    public sealed class Names(IList<string> list) : ReadOnlyCollection<string>(list);

    public sealed class Bag : IEnumerable<int>
    {
        public IEnumerator<int> GetEnumerator() => new List<int> { 1, 2 }.GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private static string Read<T>(string json)
    {
        try
        {
            return JsonSerializer.Serialize(JsonSerializer.Deserialize<T>(json, Web), Web);
        }
        catch (Exception e) when (e is NotSupportedException or JsonException)
        {
            return e.GetType().Name;
        }
    }

    [Fact]
    public void What_The_Serializer_Writes_And_Reads()
    {
        var lines = new[]
        {
            "Tags " + JsonSerializer.Serialize(new Tags { "a", "b" }, Web),
            "Lookup " + JsonSerializer.Serialize(new Lookup { ["x"] = 1 }, Web),
            "Names " + JsonSerializer.Serialize(new Names(["n"]), Web),
            "Bag " + JsonSerializer.Serialize(new Bag(), Web),
            "read Tags " + Read<Tags>("""["c"]"""),
            "read Tags object " + Read<Tags>("""{"extra":1}"""),
            "read Lookup " + Read<Lookup>("""{"y":2,"extra":3}"""),
            "read Names " + Read<Names>("""["n"]"""),
            "read Bag " + Read<Bag>("""[1]"""),
        };

        Assert.Equal(
            [
                """Tags ["a","b"]""",
                """Lookup {"x":1}""",
                """Names ["n"]""",
                """Bag [1,2]""",
                """read Tags ["c"]""",
                "read Tags object JsonException",
                // The extra property is a key, not the property.
                """read Lookup {"y":2,"extra":3}""",
                "read Names NotSupportedException",
                "read Bag NotSupportedException",
            ],
            lines);
    }

    internal const string Backend = """
        using System.Collections;
        using System.Collections.ObjectModel;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.Extensions.DependencyInjection;

        namespace Backend;

        public static class Startup
        {
            public static void Configure(IServiceCollection services) => services.AddControllers();
        }

        public sealed record Item(int Id);
        public sealed class Tags : List<string> { public int Extra { get; set; } }
        public sealed class Page<T> : List<T> { public int Total { get; set; } }
        public sealed class Items : Collection<Item>;
        public sealed class Lookup : Dictionary<string, int> { public int Extra { get; set; } }
        public sealed class Names(IList<string> list) : ReadOnlyCollection<string>(list);
        public sealed class Bag : IEnumerable<int>
        {
            public IEnumerator<int> GetEnumerator() => new List<int> { 1, 2 }.GetEnumerator();
            IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        }

        public sealed record Sent(Tags Tags, Page<Item> Page, Items Items, Lookup Lookup);
        public sealed record Report(Names Names, Bag Bag);

        [ApiController, Route("api/sent")]
        public class SentController : ControllerBase
        {
            [HttpGet] public Sent Get() => new(
                new Tags { "a", "b" },
                new Page<Item> { new Item(1), new Item(2) },
                new Items { new Item(3) },
                new Lookup { ["x"] = 1 });

            [HttpPost] public string Echo(Sent sent) =>
                $"{string.Join(",", sent.Tags)} {string.Join(",", sent.Page.Select(i => i.Id))} {string.Join(",", sent.Items.Select(i => i.Id))} "
                + string.Join(",", sent.Lookup.Select(p => $"{p.Key}={p.Value}"));

            [HttpGet("report")] public Report GetReport() => new(new Names(["n"]), new Bag());
        }
        """;

    private static readonly Lazy<InlineDotNetClient> Client = new(() => InlineDotNetClient.Generate(Backend));

    [Fact]
    public void The_Records_Have_The_Collections_And_No_Record_Of_A_Collection_Class()
    {
        var contracts = Client.Value.Files.Single(f => f.RelativePath == "Contracts.cs").Contents;

        Assert.Contains("System.Collections.Generic.IList<string> Tags", contracts, StringComparison.Ordinal);
        Assert.Contains("System.Collections.Generic.IList<Item> Page", contracts, StringComparison.Ordinal);
        Assert.Contains("System.Collections.Generic.IList<Item> Items", contracts, StringComparison.Ordinal);
        Assert.Contains("System.Collections.Generic.IReadOnlyDictionary<string, int> Lookup", contracts, StringComparison.Ordinal);
        Assert.Contains("System.Collections.Generic.IReadOnlyList<string> Names", contracts, StringComparison.Ordinal);
        Assert.Contains("System.Collections.Generic.IEnumerable<int> Bag", contracts, StringComparison.Ordinal);
        Assert.DoesNotContain("record Tags", contracts, StringComparison.Ordinal);
        Assert.DoesNotContain("record Page", contracts, StringComparison.Ordinal);
        Assert.DoesNotContain("Extra", contracts, StringComparison.Ordinal);
    }

    [Fact(Timeout = 30_000)]
    public async Task The_Collections_Round_Trip()
    {
        await using var backend = await InlineBackend.HostAsync(Backend);

        var (_, sent) = await Client.Value.ResultAsync(backend, "SentClient", "GetAsync");
        Assert.EndsWith("→ a,b 1,2 3 x=1", await Client.Value.CallAsync(backend, "SentClient", "EchoAsync", sent));

        var (_, report) = await Client.Value.ResultAsync(backend, "SentClient", "GetReportAsync");
        Assert.Equal("n 1,2", $"{string.Join(",", (IEnumerable<string>)((dynamic)report!).Names)} {string.Join(",", (IEnumerable<int>)((dynamic)report).Bag)}");
    }
}
