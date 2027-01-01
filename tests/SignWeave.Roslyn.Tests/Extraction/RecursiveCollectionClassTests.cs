using SignWeave.Core.Diagnostics;
using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #467, ADR 0042: a collection class whose elements lead back to it has no finite list or
/// map, so a reference to it is the any-type, reported as SW4002. Newtonsoft's <c>JToken</c> is
/// one, and <c>JObject</c> and <c>JArray</c> derive from it. Before, the generator ended with a
/// stack overflow.
/// </summary>
public sealed class RecursiveCollectionClassTests
{
    private static readonly ExtractionResult Extracted = Extract();

    private static ExtractionResult Extract()
    {
        var compilation = CompilationFixture.Build("""
            using System.Collections;
            using System.Collections.Generic;
            using System.Text.Json.Serialization;
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.AspNetCore.SignalR;

            namespace Test;

            public sealed record Item(int Id);
            public sealed class Box<T> { public T? Value { get; set; } }
            public class Page<T> : List<T>;

            public class Tree : List<Tree>;
            public sealed class Pine : Tree;
            public sealed class Folder : Dictionary<string, List<Folder?>>;
            public sealed class Left : List<Right>;
            public sealed class Right : List<Left[]>;
            public sealed class Boxed : List<Box<Boxed>>;
            public sealed class Paged : Page<Paged>;
            public sealed class ThroughPage : List<Page<ThroughPage>>;
            public sealed class Fixed<T> : List<Fixed<int>>;
            public sealed class Growing<T> : List<Growing<List<T>>>;

            public sealed class Paging<T> { public sealed class Items : List<T>; }
            public sealed class InGeneric : List<Paging<InGeneric>.Items>;
            public abstract class BothWays : IReadOnlyDictionary<string, int>, IDictionary<string, BothWays> { MEMBERS(int, BothWays) }

            // The shape of Newtonsoft's JToken, JObject, JArray and JValue.
            public abstract class Token : IEnumerable<Token>
            {
                public IEnumerator<Token> GetEnumerator() => throw null!;
                IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
            }
            public sealed class Value : Token;

            public sealed class Forest : List<Tree>;
            public sealed class Nested : List<Page<Page<Item>>>;
            public sealed class Six : Page<Page<Page<Page<Page<Page<Page<Item>>>>>>>;
            public abstract class OtherWay : IReadOnlyDictionary<string, OtherWay>, IDictionary<string, int> { MEMBERS(OtherWay, int) }
            public class Ids<T> : List<System.Guid>;
            public sealed class Unused : List<Ids<Unused>>;
            public sealed class Around : List<Page<Ids<Around>>>;
            public class Listed<T> : List<T> { public Listed<List<T>>? NotWritten { get; set; } }
            public sealed class AroundListed : List<Listed<Ids<AroundListed>>>;
            [JsonConverter(typeof(Converter<Converted>))] public class Converted : List<Converted>;
            public sealed class BelowConverted : Converted;
            public class Deep : List<Deep> { public int Depth { get; set; } }
            [JsonConverter(typeof(Converter<Special>))] public sealed class Special : Deep { public string? Name { get; set; } }
            public sealed class Converter<T> : JsonConverter<T>
            {
                public override T Read(ref System.Text.Json.Utf8JsonReader reader, System.Type type, System.Text.Json.JsonSerializerOptions options) => throw null!;
                public override void Write(System.Text.Json.Utf8JsonWriter writer, T value, System.Text.Json.JsonSerializerOptions options) => throw null!;
            }
            [JsonDerivedType(typeof(Leaf), "leaf"), JsonDerivedType(typeof(Group), "group")] public class Node { public int Id { get; set; } }
            public sealed class Leaf : Node;
            public sealed class Group : Node, IEnumerable<Group>
            {
                public IEnumerator<Group> GetEnumerator() => throw null!;
                IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
            }
            public sealed class Ring : List<Link>;
            public sealed record Link(Ring? Next);

            public sealed record Holder(
                Tree Tree, Pine Pine, Folder Folder, Left Left, Right Right, Boxed Boxed, Paged Paged,
                ThroughPage ThroughPage, Fixed<int> Fixed, Growing<int> Growing, Token Token, Value Value, InGeneric InGeneric, BothWays BothWays,
                Forest Forest, Fixed<string> FixedText, Page<ThroughPage> Pages, Box<Tree> Box, Nested Nested, Six Six, Ring Ring,
                OtherWay OtherWay, Unused Unused, Page<Around> Around, Listed<AroundListed> AroundListed, BelowConverted BelowConverted, Special Special, Node Node, Group Group);

            [ApiController, Route("things")]
            public sealed class ThingsController : ControllerBase
            {
                [HttpGet] public Holder Get() => default!;
                [HttpPost] public Tree Post([FromBody] Token body) => default!;
                [HttpGet("query")] public int Query([FromQuery] Tree tree, [FromQuery] Folder folder, [FromQuery] Written written, [FromQuery] Wanted wanted) => 0;
                [HttpPost("form")] public int Form([FromForm] Wanted wanted, [FromForm] Folder folder) => 0;
                [HttpGet("route/{tree}")] public int Route(Tree tree) => 0;
            }

            public sealed class Wanted { public int Id { get; set; } public Tree? Tree { get; set; } public Written? Written { get; set; } }

            // JSON has the converter's form, which the model does not know; model binding has no converter.
            [JsonConverter(typeof(Converter<Written>))] public sealed class Written : List<Written>;

            public interface INodes : IList<INodes>;
            public interface INodeMap : IDictionary<string, INodeMap>;
            public sealed class Nodes : List<INodesOfNodes>;
            public interface INodesOfNodes : IEnumerable<Nodes>;
            public class Grow<T> { public int Id { get; set; } public Grow<List<T>>? Next { get; set; } }
            public class Demanding<T> { [FromHeader] public Demanding<List<T>> Next { get; set; } = new(); }
            public sealed class WithDemanding { public int Id { get; set; } public Demanding<int> Inner { get; set; } = new(); }
            public class Wide<T> { public int Id { get; set; } public Wide<List<T>>? A { get; set; } public Wide<T[]>? B { get; set; } public Broad<HashSet<T>>? C { get; set; } }
            public class Broad<T> { public int Id { get; set; } public Broad<List<T>>? A { get; set; } public Wide<T[]>? B { get; set; } public Far<HashSet<T>>? C { get; set; } }
            public class Far<T> { public int Id { get; set; } public Far<List<T>>? A { get; set; } public Wide<T[]>? B { get; set; } public Broad<HashSet<T>>? C { get; set; } }
            public class Opt<T> { public T? Value { get; set; } }
            public class O1 { public Opt<O2>? N { get; set; } } public class O2 { public Opt<O3>? N { get; set; } } public class O3 { public Opt<O4>? N { get; set; } }
            public class O4 { public Opt<O5>? N { get; set; } } public class O5 { public Opt<O6>? N { get; set; } } public class O6 { public Opt<O7>? N { get; set; } }
            public class O7 { public int Last { get; set; } }
            public sealed record L1(List<L2> L); public sealed record L2(List<L3> L); public sealed record L3(List<L4> L); public sealed record L4(List<L5> L);
            public sealed record L5(List<L6> L); public sealed record L6(List<L7> L); public sealed record L7(IAsyncEnumerable<int> Items);
            public sealed record Added<T>(Added<KeyValuePair<T, IAsyncEnumerable<int>>>? Next);
            public class IdOf<T> { public int Key { get; set; } }
            public class Change<T> { public T? From { get; set; } public T? To { get; set; } }
            public class Order { public int Number { get; set; } public Change<IdOf<Order>>? Parent { get; set; } }
            public class Named<T> { public string Name { get; set; } = null!; public T? Value { get; set; } }
            public class Inside { public int X { get; set; } public Named<IdOf<Inside>> Next { get; set; } = new(); }
            public sealed class WithGrow { public int X { get; set; } public Grow<int>? Grow { get; set; } }

            [ApiController, Route("more")]
            public sealed class MoreController : ControllerBase
            {
                [HttpGet("a")] public int List([FromQuery] INodes nodes) => 0;
                [HttpGet("b")] public int Map([FromQuery] INodeMap nodes) => 0;
                [HttpGet("c")] public int Through([FromQuery] Nodes nodes) => 0;
                [HttpGet("d")] public int Nested([FromQuery] InGeneric nodes) => 0;
                [HttpGet("e")] public int Framework([FromQuery] Microsoft.Shop.Tree tree) => 0;
                [HttpGet("f")] public int Query([FromQuery] Grow<int> grow) => 0;
                [HttpGet("g")] public int Demands([FromQuery] WithDemanding wanted) => 0;
                [HttpGet("i")] public int WideQuery([FromQuery] Wide<int> wide) => 0;
                [HttpGet("j")] public int Wrapped([FromQuery] O1 wrapped) => 0;
                [HttpGet("k")] public int Changed([FromQuery] Change<Order> changed) => 0;
                [HttpGet("l")] public int Required([FromQuery] Named<Inside> named) => 0;
                [HttpPost("h")] public int Form([FromForm] WithGrow wanted) => 0;
            }

            public class GrowSet<T> : SortedSet<GrowSet<List<T>>>;
            public class GrowList<T> : List<GrowList<List<T>>> { public GrowList<List<T>>? Parent { get; set; } }
            public sealed record WithStream<T>(T Value, WithStream<List<T>>? Next, IAsyncEnumerable<int>? Items);

            public sealed class Streams<T> { public IAsyncEnumerable<T>? Items { get; set; } }
            public static class Outer<T> { public sealed class Inner { public T? Value { get; set; } public Outer<Streams<int>>.Inner? Next { get; set; } } }
            public static class More<T> { public sealed class Inner { public T? Value { get; set; } public More<Streams<T>>.Inner? Next { get; set; } } }

            public sealed class Live { public IAsyncEnumerable<int>? Items { get; set; } }
            public static class Feed<T> { public sealed class Page { [JsonIgnore] public Feed<T[]>.Page? Raw { get; set; } public Feed<List<Live>>.Page? Next { get; set; } } }

            public static class Crud<T>
            {
                public enum EntryKind { Add, Remove }
                public sealed record Entry(int Id, EntryKind Kind);
                public sealed record Linked(T Value, Whole? Back);
                public sealed record Whole(EntryKind Kind, List<Linked> Links);
            }

            public sealed class ThingsHub : Hub
            {
                public Crud<Live>.Entry NotNamed() => default!;
                public Crud<Live>.Whole StreamingLinked() => default!;
                public Tree Echo(Folder folder) => default!;
                public Grow<int> Growing() => default!;
                public GrowSet<int> GrowingSet() => default!;
                public GrowList<int> GrowingList() => default!;
                public Wide<int> GrowingWide() => default!;
                public WithStream<int> Streaming() => default!;
                public L1 StreamingDeep() => default!;
                public Added<int> StreamingAdded() => default!;
                public Outer<int>.Inner StreamingNested() => default!;
                public More<int>.Inner StreamingNestedMore() => default!;
                public Feed<int>.Page NotWritten() => default!;
            }

            }

            namespace Microsoft.Shop { public sealed class Tree : List<Tree>; }
            """
            .Replace("namespace Test;", "namespace Test {", StringComparison.Ordinal)
            .Replace("MEMBERS(int, BothWays)", DictionaryMembers("int", "BothWays"), StringComparison.Ordinal)
            .Replace("MEMBERS(OtherWay, int)", DictionaryMembers("OtherWay", "int"), StringComparison.Ordinal));
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));
        return SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Test",
            Target = "typescript",
        });
    }

    /// <summary>The members of a class that is an <c>IReadOnlyDictionary</c> of one value type and an <c>IDictionary</c> of another.</summary>
    private static string DictionaryMembers(string read, string written) => $$"""
        {{read}} IReadOnlyDictionary<string, {{read}}>.this[string key] => throw null!;
        IEnumerable<string> IReadOnlyDictionary<string, {{read}}>.Keys => throw null!;
        IEnumerable<{{read}}> IReadOnlyDictionary<string, {{read}}>.Values => throw null!;
        int IReadOnlyCollection<KeyValuePair<string, {{read}}>>.Count => 0;
        bool IReadOnlyDictionary<string, {{read}}>.ContainsKey(string key) => false;
        bool IReadOnlyDictionary<string, {{read}}>.TryGetValue(string key, out {{read}} value) => throw null!;
        IEnumerator<KeyValuePair<string, {{read}}>> IEnumerable<KeyValuePair<string, {{read}}>>.GetEnumerator() => throw null!;
        {{written}} IDictionary<string, {{written}}>.this[string key] { get => throw null!; set => throw null!; }
        ICollection<string> IDictionary<string, {{written}}>.Keys => throw null!;
        ICollection<{{written}}> IDictionary<string, {{written}}>.Values => throw null!;
        void IDictionary<string, {{written}}>.Add(string key, {{written}} value) { }
        bool IDictionary<string, {{written}}>.ContainsKey(string key) => false;
        bool IDictionary<string, {{written}}>.Remove(string key) => false;
        bool IDictionary<string, {{written}}>.TryGetValue(string key, out {{written}} value) => throw null!;
        int ICollection<KeyValuePair<string, {{written}}>>.Count => 0;
        bool ICollection<KeyValuePair<string, {{written}}>>.IsReadOnly => false;
        void ICollection<KeyValuePair<string, {{written}}>>.Add(KeyValuePair<string, {{written}}> item) { }
        void ICollection<KeyValuePair<string, {{written}}>>.Clear() { }
        bool ICollection<KeyValuePair<string, {{written}}>>.Contains(KeyValuePair<string, {{written}}> item) => false;
        void ICollection<KeyValuePair<string, {{written}}>>.CopyTo(KeyValuePair<string, {{written}}>[] array, int index) { }
        bool ICollection<KeyValuePair<string, {{written}}>>.Remove(KeyValuePair<string, {{written}}> item) => false;
        IEnumerator<KeyValuePair<string, {{written}}>> IEnumerable<KeyValuePair<string, {{written}}>>.GetEnumerator() => throw null!;
        IEnumerator IEnumerable.GetEnumerator() => throw null!;
        """;

    private static RestOperation Operation(string resource, string name)
        => Extracted.Model.Rest.Single(r => r.Name == resource).Operations.Single(o => o.Name == name);

    private static TypeRef Field(string name)
        => Extracted.Model.Types.OfType<RecordType>().Single(t => t.Name == "Holder").Fields.Single(f => f.Name == name).Type;

    private static bool IsAny(TypeRef? type) => type is PrimitiveRef { Kind: PrimitiveKind.Object };

    [Theory]
    [InlineData("Tree")]
    [InlineData("Pine")]
    [InlineData("Folder")]
    [InlineData("Left")]
    [InlineData("Right")]
    [InlineData("Boxed")]
    [InlineData("Paged")]
    [InlineData("ThroughPage")]
    [InlineData("Fixed")]
    [InlineData("Growing")]
    [InlineData("Token")]
    [InlineData("Value")]
    [InlineData("Pages", "Page<T>")]
    [InlineData("InGeneric")]
    [InlineData("BothWays")]
    [InlineData("Group")]
    public void A_Collection_Class_That_Leads_Back_To_Itself_Is_The_Any_Type(string member, string? type = null)
    {
        Assert.True(IsAny(Field(member)), $"{member}: {Field(member)}");
        var warning = Assert.Single(Extracted.Diagnostics, d => d.Code == DiagnosticCatalog.DanglingTypeReference.Code && d.Subject == $"Test.Holder.{member}");
        Assert.Contains($"references 'Test.{type ?? member}", warning.Message, StringComparison.Ordinal);
        Assert.Contains(member == "Group" ? "which is not typed here" : "which is not generated", warning.Message, StringComparison.Ordinal);
        Assert.Contains("a collection that holds itself", warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_Collection_Of_One_Keeps_Its_Own_Shape()
    {
        Assert.True(IsAny(Assert.IsType<ListTypeRef>(Field("Forest")).Element));
        Assert.True(IsAny(Assert.IsType<ListTypeRef>(Field("FixedText")).Element));
        Assert.True(IsAny(Assert.Single(Assert.IsType<NamedTypeRef>(Field("Box")).TypeArguments)));
    }

    [Fact]
    public void A_Nested_Collection_And_A_Cycle_Through_A_Record_Stay_Typed()
    {
        var page = Assert.IsType<ListTypeRef>(Assert.IsType<ListTypeRef>(Field("Nested")).Element);
        Assert.EndsWith("Item", Assert.IsType<NamedTypeRef>(Assert.IsType<ListTypeRef>(page.Element).Element).Target.Value, StringComparison.Ordinal);
        var depth = 0;
        for (var six = Field("Six"); six is ListTypeRef inner; six = inner.Element)
            depth++;
        Assert.Equal(7, depth);
        Assert.EndsWith("Link", Assert.IsType<NamedTypeRef>(Assert.IsType<ListTypeRef>(Field("Ring")).Element).Target.Value, StringComparison.Ordinal);
    }

    /// <summary>A class that only looks like one: the other dictionary interface, an unused type argument, a converter.</summary>
    [Fact]
    public void A_Collection_That_Does_Not_Hold_Itself_Stays_Typed()
    {
        Assert.Equal(PrimitiveKind.Int32, Assert.IsType<PrimitiveRef>(Assert.IsType<MapTypeRef>(Field("OtherWay")).Value).Kind);
        Assert.Equal(PrimitiveKind.Guid, Assert.IsType<PrimitiveRef>(Assert.IsType<ListTypeRef>(Assert.IsType<ListTypeRef>(Field("Unused")).Element).Element).Kind);
        foreach (var around in (string[])["Around", "AroundListed"])
        {
            var innermost = Field(around);
            for (var i = 0; i < 4; i++)
                innermost = Assert.IsType<ListTypeRef>(innermost).Element;
            Assert.Equal(PrimitiveKind.Guid, Assert.IsType<PrimitiveRef>(innermost).Kind);
        }
        Assert.EndsWith("Converted", Assert.IsType<NamedTypeRef>(Assert.IsType<ListTypeRef>(Field("BelowConverted")).Element).Target.Value, StringComparison.Ordinal);
    }

    /// <summary>A record another type needs is still there: a variant of a union, and the base of a class with a converter.</summary>
    [Fact]
    public void A_Variant_And_A_Base_Keep_Their_Record()
    {
        var names = Extracted.Model.Types.Select(t => t.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var variant in Extracted.Model.Types.OfType<UnionType>().Single(u => u.Name == "Node").Variants)
            Assert.Contains(Extracted.Model.Types, t => t.Id == variant.Target);
        Assert.Contains("Group", names);
        var special = Extracted.Model.Types.OfType<RecordType>().Single(t => t.Name == "Special");
        Assert.Contains(Extracted.Model.Types, t => t.Id == special.BaseType);
    }

    [Fact]
    public void A_Body_A_Response_And_A_Hub_Payload_Are_The_Any_Type()
    {
        var post = Operation("Things", "Post");
        Assert.True(IsAny(post.Body!.Type));
        Assert.True(IsAny(post.Responses.Single(r => r.StatusCode == 200).BodyTypes.Single()));
        var echo = Extracted.Model.Hubs.Single().ServerMethods.Single(m => m.Name == "Echo");
        Assert.True(IsAny(echo.ReturnType));
        Assert.True(IsAny(echo.Parameters.Single().Type));
    }

    [Fact]
    public void A_Query_And_A_Form_Leave_It_Out_And_Say_So()
    {
        var wanted = Assert.Single(Operation("Things", "Query").Parameters);
        Assert.Equal("Id", Assert.Single(wanted.QueryMembers!).Key);
        Assert.Equal("id", Assert.Single(Operation("Things", "Form").Form!.Fields).Name);

        var query = Extracted.Diagnostics.Where(d => d.Code == DiagnosticCatalog.QueryMemberOmitted.Code && d.Subject == "Things.Query").Select(d => d.Message).ToList();
        foreach (var left in (string[])["'tree'", "'folder'", "'written'", "wanted.Tree", "wanted.Written"])
            Assert.Contains(query, m => m.Contains(left, StringComparison.Ordinal) && m.Contains("Bind its values", StringComparison.Ordinal));
        var form = Extracted.Diagnostics.Where(d => d.Subject == "Things.Form").Select(d => d.Message).ToList();
        foreach (var left in (string[])["Tree", "Written", "folder"])
            Assert.Contains(form, m => m.Contains(left, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("List")]
    [InlineData("Map")]
    [InlineData("Through")]
    [InlineData("Nested")]
    [InlineData("Framework")]
    public void A_Query_Parameter_Of_Any_Such_Type_Is_Left_Out(string operation)
    {
        Assert.Empty(Operation("More", operation).Parameters);
        Assert.Contains(Extracted.Diagnostics, d => d.Code == DiagnosticCatalog.QueryMemberOmitted.Code && d.Subject == $"More.{operation}");
    }

    /// <summary><c>Grow&lt;T&gt;</c> holds a <c>Grow&lt;List&lt;T&gt;&gt;</c>: a new type each time, which no check for the same type stops.</summary>
    [Fact]
    public void A_Generic_Class_That_Grows_Has_An_End_In_A_Query_A_Form_And_A_Hub()
    {
        Assert.Equal("Id", Assert.Single(Operation("More", "Query").Parameters).QueryMembers![0].Key);
        Assert.Equal("Id", Assert.Single(Assert.Single(Operation("More", "Demands").Parameters).QueryMembers!).Key);
        Assert.Equal(["x", "grow"], Operation("More", "Form").Form!.Fields.Select(f => f.Name));
        foreach (var operation in (string[])["Query", "Form"])
            Assert.Contains(Extracted.Diagnostics, d => d.Subject == $"More.{operation}" && d.Message.Contains("contains itself", StringComparison.Ordinal));

        Assert.Equal(["Echo", "Growing", "GrowingList", "GrowingSet", "GrowingWide", "NotNamed", "NotWritten"], Extracted.Model.Hubs.Single().ServerMethods.Select(m => m.Name).Order(StringComparer.Ordinal));
        foreach (var method in (string[])["Streaming", "StreamingDeep", "StreamingAdded", "StreamingNested", "StreamingNestedMore", "StreamingLinked"])
            Assert.Contains(Extracted.Diagnostics, d => d.Code == DiagnosticCatalog.HubAsyncStreamInPayload.Code && d.Subject == $"ThingsHub.{method}");
        Assert.InRange(Extracted.Diagnostics.Count(d => d.Subject == "More.WideQuery"), 1, 30);
    }

    /// <summary>One wrapper at six levels, each time around another type, has an end.</summary>
    [Fact]
    public void A_Generic_Class_Around_Another_Type_Each_Time_Is_Sent_To_Its_Last_Member()
    {
        var keys = new List<string>();
        for (var members = Assert.Single(Operation("More", "Wrapped").Parameters).QueryMembers; members is not null; members = members[0].Members)
            keys.Add(Assert.Single(members).Key);
        Assert.Equal("N.Value.N.Value.N.Value.N.Value.N.Value.N.Value.Last", keys[^1]);
        Assert.DoesNotContain(Extracted.Diagnostics, d => d.Subject == "More.Wrapped");
    }

    /// <summary>
    /// <c>Change&lt;Order&gt;</c> has a <c>Change&lt;IdOf&lt;Order&gt;&gt;</c> in it, which is larger and has an
    /// end: nothing in the definitions grows. The server demands <c>Value.Next.Name</c> as soon as
    /// another key is under <c>Value</c>, so a client that left it out could not send one.
    /// </summary>
    [Fact]
    public void A_Larger_Construction_That_Is_Written_Out_Is_Sent()
    {
        static IEnumerable<string> Keys(IReadOnlyList<RestQueryMember> members) => members.SelectMany(m => m.Members is { } nested ? Keys(nested) : [m.Key]);
        Assert.Equal(
            ["From.Number", "From.Parent.From.Key", "From.Parent.To.Key", "To.Number", "To.Parent.From.Key", "To.Parent.To.Key"],
            Keys(Assert.Single(Operation("More", "Changed").Parameters).QueryMembers!));
        Assert.Equal(["Name", "Value.X", "Value.Next.Name", "Value.Next.Value.Key"], Keys(Assert.Single(Operation("More", "Required").Parameters).QueryMembers!));
        Assert.DoesNotContain(Extracted.Diagnostics, d => d.Subject is "More.Changed" or "More.Required");
        Assert.True(Extracted.Model.Types.OfType<RecordType>().Single(t => t.Name == "Inside").Fields.Single(f => f.Name == "Next").IsRequired);
    }

    /// <summary>The search for an async stream does not call itself, so a long way through the model is no stack overflow.</summary>
    [Fact]
    public void A_Hub_Payload_Can_Lead_Through_Thousands_Of_Types()
    {
        const int count = 3000;
        var types = string.Join("\n", Enumerable.Range(0, count).Select(i => $"public sealed record R{i}(List<R{i + 1}>? Next);"));
        var compilation = CompilationFixture.Build($$"""
            using System.Collections.Generic;
            using Microsoft.AspNetCore.SignalR;
            namespace Test;
            {{types}}
            public sealed record R{{count}}(IAsyncEnumerable<int>? Items);
            public sealed class ThingsHub : Hub { public R0 Get() => default!; public R1 Next() => default!; public int Count() => 0; }
            """);
        var result = SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions { GeneratorVersion = "0.1.0-test", SourceProjectName = "Test", Target = "typescript" });
        Assert.Equal("Count", Assert.Single(result.Model.Hubs.Single().ServerMethods).Name);
        Assert.All(result.Diagnostics.Where(d => d.Code == DiagnosticCatalog.HubAsyncStreamInPayload.Code), d => Assert.Contains($"(Test.R{count}.Items)", d.Message, StringComparison.Ordinal));
    }

    [Fact]
    public void Such_A_Class_Has_No_Record()
        => Assert.DoesNotContain(Extracted.Model.Types, t => t.Name is "Tree" or "Pine" or "Folder" or "Left" or "Right" or "Boxed" or "Paged"
            or "ThroughPage" or "Fixed" or "Growing" or "Token" or "Value" or "InGeneric" or "BothWays");
}
