using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #293, ADR 0042: a class of the backend's that derives from a collection is the collection
/// System.Text.Json writes, wherever JSON carries it: a member, a body, a response, a hub
/// payload. Its own properties are not on the wire, and it gets no record. A query and a form are
/// model binding's, and stay as they were.
/// </summary>
public sealed class CollectionClassExtractionTests
{
    private static Model Extract()
    {
        var compilation = Compile();
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));
        return SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Test",
            Target = "typescript",
        }).Model;
    }

    private static Microsoft.CodeAnalysis.Compilation Compile() => CompilationFixture.Build("""
        using System.Collections;
        using System.Collections.Generic;
        using System.Collections.ObjectModel;
        using System.Text.Json.Serialization;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.AspNetCore.SignalR;

        namespace Test;

        public sealed record Item(int Id);
        public sealed class Tags : List<string> { public int Extra { get; set; } }
        public sealed class Page<T> : List<T> { public int Total { get; set; } }
        public sealed class Items : Collection<Item>;
        public sealed class Names(IList<string> list) : ReadOnlyCollection<string>(list);
        public sealed class Unique : HashSet<int>;
        public sealed class Lookup : Dictionary<string, Item> { public int Extra { get; set; } }
        public sealed class Bag : IEnumerable<int>
        {
            public IEnumerator<int> GetEnumerator() => throw null!;
            IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        }
        public sealed class Raw : ArrayList;
        [JsonConverter(typeof(CsvConverter))] public sealed class Csv : List<string>;
        public sealed class CsvConverter : JsonConverter<Csv>
        {
            public override Csv Read(ref System.Text.Json.Utf8JsonReader reader, System.Type type, System.Text.Json.JsonSerializerOptions options) => throw null!;
            public override void Write(System.Text.Json.Utf8JsonWriter writer, Csv value, System.Text.Json.JsonSerializerOptions options) => throw null!;
        }

        public sealed record Holder(Tags Tags, Page<Item> Page, Items Items, Names Names, Unique Unique, Lookup Lookup, Bag Bag, Raw Raw, Csv Csv);

        [ApiController, Route("things")]
        public sealed class ThingsController : ControllerBase
        {
            [HttpGet] public Holder Get() => default!;
            [HttpPost] public Tags Post(Page<Item> page) => default!;
        }

        public sealed class ThingsHub : Hub
        {
            public Tags Echo(Lookup lookup) => default!;
        }
        """);

    private static string Describe(TypeRef type) => type switch
    {
        ListTypeRef list => $"{list.Shape}<{Describe(list.Element)}>",
        MapTypeRef map => $"Map<{Describe(map.Key)}, {Describe(map.Value)}>",
        NamedTypeRef named => named.Target.Value.Split('.')[^1],
        PrimitiveRef primitive => primitive.Kind.ToString(),
        _ => type.GetType().Name,
    };

    [Fact]
    public void A_Member_Is_The_Collection_On_The_Wire()
    {
        var holder = Extract().Types.OfType<RecordType>().Single(t => t.Name == "Holder");

        Assert.Equal(
            [
                "Tags List<String>",
                "Page List<Item>",
                "Items List<Item>",
                "Names ReadOnlyList<String>",
                "Unique Set<Int32>",
                "Lookup Map<String, Item>",
                "Bag Enumerable<Int32>",
                // No IEnumerable<T>: no element type to say; as before.
                "Raw Raw",
                // A converter of its own writes it, not as a list: as before.
                "Csv Csv",
            ],
            holder.Fields.Select(f => $"{f.Name} {Describe(f.Type)}"));
    }

    [Fact]
    public void A_Collection_Class_Has_No_Record_And_Its_Elements_Do()
    {
        var names = Extract().Types.Select(t => t.Name).ToHashSet();

        Assert.Contains("Item", names);
        Assert.DoesNotContain("Tags", names);
        Assert.DoesNotContain("Page", names);
        Assert.DoesNotContain("Lookup", names);
    }

    [Fact]
    public void A_Body_A_Response_And_A_Hub_Payload_Are_The_Collection()
    {
        var model = Extract();
        var post = model.Rest.Single().Operations.Single(o => o.Method == RestMethod.Post);
        var echo = model.Hubs.Single().ServerMethods.Single();

        Assert.Equal("List<Item>", Describe(post.Body!.Type));
        Assert.Equal("List<String>", Describe(post.Responses.Single(r => r.StatusCode == 200).Type!));
        Assert.Equal("Map<String, Item>", Describe(echo.Parameters.Single().Type));
        Assert.Equal("List<String>", Describe(echo.ReturnType!));
    }
}
