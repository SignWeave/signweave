using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #273, ADR 0019 addendum: an annotation joins the arm the return type declares for its status,
/// and two declarations that are one form on the wire are one body, the annotation's: a
/// collection of any shape over the same element, a declared <c>object</c> (which says nothing),
/// and a structurally identical type.
/// </summary>
public sealed class AnnotationJoinTests
{
    private const string Types = """
        public class Item { public int Id { get; set; } public string Name { get; set; } = ""; }
        public class ItemCopy { public string Name { get; set; } = ""; public int Id { get; set; } }
        public class ItemDto { public int Id { get; set; } public string Name { get; set; } = ""; public string Extra { get; set; } = ""; }
        public class ItemMaybe { public int Id { get; set; } public string? Name { get; set; } }
        public class ItemOmits { [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int Id { get; set; } public string Name { get; set; } = ""; }
        public class Holder { public Item Inner { get; set; } = new(); public List<Item> All { get; set; } = []; }
        public class HolderCopy { public ItemCopy Inner { get; set; } = new(); public Item[] All { get; set; } = []; }
        public class HolderOther { public ItemDto Inner { get; set; } = new(); public List<Item> All { get; set; } = []; }
        public class Base { public int Id { get; set; } }
        public class Derived : Base { public string Name { get; set; } = ""; }
        public record ItemRecord(int Id, string Name);
        public class Renamed { [JsonPropertyName("Id")] public int Key { get; set; } public string Name { get; set; } = ""; }
        public class Page<T> { public List<T> Items { get; set; } = []; public int Total { get; set; } }
        public class Box<T> { public T Value { get; set; } = default!; }
        public class Two<A, B> { public A First { get; set; } = default!; public B Second { get; set; } = default!; }
        public class Report { public Box<int?> Value { get; set; } = new(); }
        public class ReportCopy { public Box<int> Value { get; set; } = new(); }
        public enum Color { Red, Green }
        public class EnumConvA { [JsonConverter(typeof(JsonStringEnumConverter))] public Color C { get; set; } }
        public class EnumConvB { public Color C { get; set; } }
        public class BytesA { public byte[] Data { get; set; } = []; }
        public class BytesB { public List<byte> Data { get; set; } = []; }
        """;

    private static RestOperation Extract(string action)
    {
        var compilation = CompilationFixture.Build($$"""
            using System.Collections.Generic;
            using System.Text.Json.Serialization;
            using System.Threading.Tasks;
            using Microsoft.AspNetCore.Mvc;
            namespace Test;
            {{Types}}
            [ApiController, Route("t")] public sealed class TController : ControllerBase
            {
                {{action}}
            }
            """);
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));
        return SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Test",
            Target = "typescript",
        }).Model.Rest.Single().Operations.Single();
    }

    private static string Describe(TypeRef type) => type switch
    {
        NamedTypeRef named => named.Target.Value.Replace("Test.", "", StringComparison.Ordinal)
            + (named.TypeArguments.Count == 0 ? "" : "<" + string.Join(",", named.TypeArguments.Select((a, i) => Describe(a) + (named.NullableArguments.Contains(i) ? "?" : ""))) + ">"),
        ArrayTypeRef array => Describe(array.Element) + "[]",
        ListTypeRef list => list.Shape + "<" + Describe(list.Element) + ">",
        MapTypeRef map => "Map<" + Describe(map.Key) + "," + Describe(map.Value) + ">",
        PrimitiveRef primitive => primitive.Kind.ToString(),
        _ => type.ToString(),
    };

    private static string Bodies(RestOperation op, int status)
        => string.Join(" | ", op.Responses.Single(r => r.StatusCode == status).BodyTypes.Select(Describe))
           + (op.Responses.Single(r => r.StatusCode == status).IsBodyOptional ? " (optional)" : "");

    [Theory]
    // A sequence is a JSON array whatever its type: one form, the annotation's.
    [InlineData("ActionResult<IEnumerable<Item>>", "List<Item>")]
    [InlineData("ActionResult<List<Item>>", "Item[]")]
    [InlineData("Task<ActionResult<List<Item>>>", "IEnumerable<Item>")]
    [InlineData("ActionResult<IReadOnlyList<Item>>", "HashSet<Item>")]
    [InlineData("ActionResult<ICollection<Item>>", "IList<Item>")]
    [InlineData("ActionResult<Dictionary<string, Item>>", "IReadOnlyDictionary<string, Item>")]
    // A nullable return type writes the same JSON.
    [InlineData("ActionResult<Item?>", "Item")]
    // object says nothing about the body: the annotation is it.
    [InlineData("ActionResult<object>", "ItemDto")]
    [InlineData("object", "ItemDto")]
    [InlineData("Task<object>", "ItemDto")]
    [InlineData("ActionResult<dynamic>", "ItemDto")]
    // Structurally identical: the same members on the wire, in any order.
    [InlineData("ActionResult<Item>", "ItemCopy")]
    [InlineData("ActionResult<Item>", "ItemRecord")]
    [InlineData("ActionResult<Item>", "Derived")]
    [InlineData("ActionResult<Holder>", "HolderCopy")]
    [InlineData("ActionResult<Page<Item>>", "Page<ItemCopy>")]
    [InlineData("ActionResult<List<Item>>", "ItemCopy[]")]
    // A wire name of its own counts as the name: Renamed writes Id and Name, as Item does.
    [InlineData("ActionResult<Item>", "Renamed")]
    public void Two_Declarations_Of_One_Form_Are_One_Body_The_Annotations(string returnType, string annotated)
    {
        var op = Extract($"[HttpGet, ProducesResponseType(typeof({annotated}), 200)] public {returnType} Get() => default!;");

        var expected = Extract($"[HttpGet, ProducesResponseType(typeof({annotated}), 200)] public ActionResult<{annotated}> Get() => default!;");
        Assert.Equal(Bodies(expected, 200), Bodies(op, 200));
    }

    /// <summary>One type for the server, and for a client that reads the null where either has it (#320).</summary>
    [Theory]
    [InlineData("ActionResult<Box<string?>>", "Box<string>", "Box<T><String?>")]
    [InlineData("ActionResult<Box<string>>", "Box<string?>", "Box<T><String?>")]
    [InlineData("Task<ActionResult<Box<int?>>>", "Box<int>", "Box<T><Int32?>")]
    [InlineData("ActionResult<Box<Item?>>", "Box<ItemCopy>", "Box<T><ItemCopy?>")]
    [InlineData("ActionResult<Box<Box<string?>>>", "Box<Box<string>>", "Box<T><Box<T><String?>>")]
    [InlineData("ActionResult<List<Box<string?>>>", "Box<string>[]", "Box<T><String?>[]")]
    [InlineData("ActionResult<Two<string?, int>>", "Two<string, int?>", "Two<A, B><String?,Int32?>")]
    [InlineData("ActionResult<Box<string>>", "Box<string>", "Box<T><String>")]
    public void Type_Arguments_That_Differ_In_Their_Null_Are_One_Body_With_The_Null(string returnType, string annotated, string expected)
        => Assert.Equal(expected, Bodies(Extract($"[HttpGet, ProducesResponseType(typeof({annotated}), 200)] public {returnType} Get() => default!;"), 200));

    /// <summary>A null inside another type stays there: no record has it, so the two are no one form (#320).</summary>
    [Theory]
    [InlineData("ActionResult<Report>", "ReportCopy", "Report | ReportCopy")]
    [InlineData("ActionResult<List<Report>>", "List<ReportCopy>", "List<Report> | List<ReportCopy>")]
    public void Two_Types_Whose_Members_Differ_In_That_Null_Are_Two_Bodies(string returnType, string annotated, string expected)
        => Assert.Equal(expected, Bodies(Extract($"[HttpGet, ProducesResponseType(typeof({annotated}), 200)] public {returnType} Get() => default!;"), 200));

    [Fact]
    public void So_Are_Two_Members_Of_A_Results_Union()
        => Assert.Equal("Box<T><Int32?>", Bodies(
            Extract("[HttpGet] public Microsoft.AspNetCore.Http.HttpResults.Results<Microsoft.AspNetCore.Http.HttpResults.Ok<Box<int>>, Microsoft.AspNetCore.Http.HttpResults.Ok<Box<int?>>> Get() => default!;"), 200));

    [Theory]
    // An extra member, a member that may be null on one side only, a nested type that differs.
    [InlineData("ActionResult<Item>", "ItemDto", "Item | ItemDto")]
    [InlineData("ActionResult<Item>", "ItemMaybe", "Item | ItemMaybe")]
    // A member the server may leave out on one side only.
    [InlineData("ActionResult<Item>", "ItemOmits", "Item | ItemOmits")]
    [InlineData("ActionResult<Holder>", "HolderOther", "Holder | HolderOther")]
    // An enum the server writes as a name on one side only (a converter on the member).
    [InlineData("ActionResult<EnumConvA>", "EnumConvB", "EnumConvA | EnumConvB")]
    // byte[] is one Base64 text; a list of bytes is an array of numbers.
    [InlineData("ActionResult<byte[]>", "List<byte>", "Bytes | List<Byte>")]
    [InlineData("ActionResult<BytesA>", "BytesB", "BytesA | BytesB")]
    // An annotation of object says nothing: the declared type is the body.
    [InlineData("ActionResult<Item>", "object", "Item")]
    public void Two_Declarations_That_Differ_On_The_Wire_Are_Two_Bodies(string returnType, string annotated, string bodies)
    {
        var op = Extract($"[HttpGet, ProducesResponseType(typeof({annotated}), 200)] public {returnType} Get() => default!;");

        Assert.Equal(bodies, Bodies(op, 200));
    }

    [Fact]
    public void The_ProblemDetails_Of_An_Annotation_And_The_Frameworks_Are_One_Form()
    {
        // An untyped error annotation names the framework's ProblemDetails (decision 2), the same
        // body NotFound<ProblemDetails> has; so does an untyped one next to the validation arm of
        // the same status. A typed one there is the other answer of a pair (#358).
        var notFound = Extract("[HttpGet, ProducesResponseType(404)] public Microsoft.AspNetCore.Http.HttpResults.Results<Microsoft.AspNetCore.Http.HttpResults.Ok<Item>, Microsoft.AspNetCore.Http.HttpResults.NotFound<ProblemDetails>> Get() => default!;");
        var untyped = Extract("[HttpPost, ProducesResponseType(400)] public ActionResult<Item> Post(Item item) => item;");
        var validated = Extract("[HttpPost, ProducesResponseType(typeof(ProblemDetails), 400)] public ActionResult<Item> Post(Item item) => item;");

        Assert.Equal("Microsoft.AspNetCore.Mvc.ProblemDetails", Bodies(notFound, 404));
        Assert.Equal("Microsoft.AspNetCore.Mvc.ProblemDetails", Bodies(untyped, 400));
        Assert.Equal("Microsoft.AspNetCore.Mvc.ProblemDetails | Microsoft.AspNetCore.Mvc.ValidationProblemDetails", Bodies(validated, 400));
    }

    [Fact]
    public void An_Action_Annotation_Hides_The_Controller_Annotation_Of_The_Same_Status_Only()
    {
        var compilation = CompilationFixture.Build("""
            using Microsoft.AspNetCore.Mvc;
            namespace Test;
            public record ErrorInfo(string Code);
            public class Item { public int Id { get; set; } }
            [ApiController, Route("ctl"), ProducesResponseType(typeof(ErrorInfo), 400), ProducesResponseType(typeof(ErrorInfo), 500)]
            public class CtlController : ControllerBase
            {
                [HttpGet("a"), ProducesResponseType(typeof(ProblemDetails), 400)] public ActionResult<Item> A() => new Item();
            }
            """);
        var op = SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Test",
            Target = "typescript",
            Config = SignWeave.Tests.Shared.TestConfig.WithoutValidationArm(),
        }).Model.Rest.Single().Operations.Single();

        Assert.Equal("Microsoft.AspNetCore.Mvc.ProblemDetails", Bodies(op, 400));
        Assert.Equal("ErrorInfo", Bodies(op, 500));
    }
}
