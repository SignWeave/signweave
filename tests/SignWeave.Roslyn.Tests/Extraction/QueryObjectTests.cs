using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #29, ADR 0031: an object bound with <c>[FromQuery]</c> stays one parameter and lists the
/// members the client sends, each with the query key model binding reads it from.
/// </summary>
public sealed class QueryObjectTests
{
    private static ExtractionResult Extract(string actions, string types = "")
    {
        var compilation = CompilationFixture.Build($$"""
            using System;
            using System.Collections.Generic;
            using System.ComponentModel;
            using System.Text.Json.Serialization;
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.AspNetCore.Mvc.ModelBinding;
            namespace Test;
            public enum Order { Ascending, Descending }
            public sealed class Sorting { public string? Field { get; set; } public Order Order { get; set; } }
            public class Paging { public int? Page { get; set; } public int? Size { get; set; } }
            public sealed class Search : Paging { public string? Text { get; set; } }
            public sealed class Term { public string? Sort { get; set; } public int? Limit { get; set; } }
            public sealed class Filter
            {
                public string? Text { get; set; }
                public int Page { get; set; }
                public Order Order { get; set; }
                public DateTime? Since { get; init; }
                public List<string>? Tags { get; set; }
                public Order[]? Orders { get; set; }
                public Sorting? Sort { get; set; }
            }
            {{types}}
            public sealed record Dto(int X);
            [ApiController, Route("items")] public sealed class ItemsController : ControllerBase
            {
                {{actions}}
            }
            """);
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));

        return SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Test",
            Target = "typescript",
        });
    }

    private static RestOperation List(ExtractionResult result) => result.Model.Rest.Single().Operations.Single(o => o.Name == "List");

    /// <summary>The query members of a parameter as <c>Key:Type</c>, a nested object as <c>Key{…}</c>.</summary>
    private static string Describe(IEnumerable<RestQueryMember> members) => string.Join(" ", members.Select(m => m.Members is { } nested
        ? $"{m.Key}{(m.IsNullable ? "?" : "")}{{{Describe(nested)}}}"
        : $"{m.Key}:{Describe(m.Type)}{(m.IsNullable ? "?" : "")}"));

    private static string Describe(TypeRef type) => type switch
    {
        PrimitiveRef p => p.Kind.ToString(),
        NamedTypeRef n => n.Target.Value,
        ListTypeRef l => Describe(l.Element) + "[]",
        ArrayTypeRef a => Describe(a.Element) + "[]",
        _ => "?",
    };

    private static string DescribeQuery(RestOperation operation)
        => string.Join(" | ", operation.Parameters.Select(p => p.QueryMembers is { } members ? $"{p.Name}({Describe(members)})" : p.Name));

    [Fact]
    public void A_Query_Object_Stays_One_Parameter_And_Lists_Its_Members_By_Property_Name()
    {
        var result = Extract("[HttpGet] public ActionResult<Dto> List([FromQuery] Filter filter) => default!;");
        var parameter = Assert.Single(List(result).Parameters);

        Assert.Equal("filter", parameter.Name);
        Assert.Equal(RestParameterLocation.Query, parameter.Location);
        Assert.Equal(new NamedTypeRef { Target = new TypeId("Test.Filter") }.Target, Assert.IsType<NamedTypeRef>(parameter.Type).Target);
        Assert.True(parameter.IsRequired);
        Assert.Equal(
            "Text:String? Page:Int32 Order:Test.Order Since:DateTime? Tags:String[]? Orders:Test.Order[]? Sort?{Sort.Field:String? Sort.Order:Test.Order}",
            Describe(parameter.QueryMembers!));
        Assert.Equal(["Text", "Page", "Order", "Since", "Tags", "Orders", "Sort"], parameter.QueryMembers!.Select(m => m.Field));
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SW2007");
    }

    [Fact]
    public void A_Plain_Query_Parameter_Has_No_Members()
    {
        var operation = List(Extract("[HttpGet] public ActionResult<Dto> List([FromQuery] int page, [FromQuery] string[]? tags = null, [FromQuery] Order? order = null) => default!;"));

        Assert.All(operation.Parameters, p => Assert.Null(p.QueryMembers));
    }

    [Fact]
    public void An_Optional_Query_Object_Keeps_Its_Flags()
    {
        var parameter = List(Extract("[HttpGet] public ActionResult<Dto> List([FromQuery] Paging? paging = null) => default!;")).Parameters.Single();

        Assert.False(parameter.IsRequired);
        Assert.True(parameter.IsNullable);
        Assert.Equal("Page:Int32? Size:Int32?", Describe(parameter.QueryMembers!));
    }

    [Fact]
    public void A_Member_Is_Sent_Under_Its_Explicit_Binder_Name_Not_Its_Json_Wire_Name()
    {
        var parameter = List(Extract(
            "[HttpGet] public ActionResult<Dto> List([FromQuery] Named named) => default!;",
            """
            public sealed class Named
            {
                [FromQuery(Name = "q")] public string? Search { get; set; }
                [BindProperty(Name = "max-price")] public decimal? MaxPrice { get; set; }
                [ModelBinder(Name = "ref")] public string? Reference { get; set; }
                [JsonPropertyName("created")] public DateTime? CreatedAfter { get; set; }
            }
            """)).Parameters.Single();

        Assert.Equal("q:String? max-price:Decimal? ref:String? CreatedAfter:DateTime?", Describe(parameter.QueryMembers!));
        Assert.Equal(["Search", "MaxPrice", "Reference", "CreatedAfter"], parameter.QueryMembers!.Select(m => m.Field));
    }

    [Fact]
    public void A_Positional_Record_Is_Read_By_Its_Parameters_And_Their_Explicit_Names()
    {
        var parameter = List(Extract(
            "[HttpGet] public ActionResult<Dto> List([FromQuery] Range range) => default!;",
            "public sealed record Range([FromQuery(Name = \"from\")] DateOnly? Start, DateOnly? End);")).Parameters.Single();

        Assert.Equal("from:DateOnly? End:DateOnly?", Describe(parameter.QueryMembers!));
    }

    [Fact]
    public void Inherited_Members_Come_First()
    {
        var parameter = List(Extract("[HttpGet] public ActionResult<Dto> List([FromQuery] Search search) => default!;")).Parameters.Single();

        Assert.Equal("Page:Int32? Size:Int32? Text:String?", Describe(parameter.QueryMembers!));
    }

    [Fact]
    public void A_Member_The_Binder_Never_Reads_Is_Not_Sent()
    {
        var result = Extract(
            "[HttpGet] public ActionResult<Dto> List([FromQuery] Mixed mixed) => default!;",
            """
            public sealed class Mixed
            {
                public string? Text { get; set; }
                public string? Computed => Text;
                public string? Internal { get; private set; }
                public int[]? Fixed { get; }
                [BindNever] public string? Secret { get; set; }
                [JsonIgnore] public string? Hidden { get; set; }
                public static string? Shared { get; set; }
            }
            """);

        Assert.Equal("Text:String?", Describe(List(result).Parameters.Single().QueryMembers!));
        // Nothing is lost that the caller could have expected to arrive, so there is no warning.
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SW2007");
    }

    [Fact]
    public void A_Collection_Or_An_Object_Without_A_Setter_Is_Sent_Because_The_Binder_Fills_It_In_Place()
    {
        var parameter = List(Extract(
            "[HttpGet] public ActionResult<Dto> List([FromQuery] Holder holder) => default!;",
            """
            public sealed class Holder
            {
                public List<string> Marks { get; } = new();
                public Sorting Sort { get; } = new();
            }
            """)).Parameters.Single();

        Assert.Equal("Marks:String[] Sort{Sort.Field:String? Sort.Order:Test.Order}", Describe(parameter.QueryMembers!));
    }

    [Fact]
    public void A_Member_A_Flat_Query_Cannot_Carry_Is_Left_Out_With_A_Warning()
    {
        var result = Extract(
            "[HttpGet] public ActionResult<Dto> List([FromQuery] Wide wide) => default!;",
            """
            public sealed class Node { public string? Name { get; set; } public Node? Parent { get; set; } }
            [TypeConverter(typeof(StringConverter))] public sealed class Code { public string? Value { get; set; } }
            public sealed class Wide
            {
                public int? Page { get; set; }
                public List<Sorting>? Sorts { get; set; }
                public Dictionary<string, string>? Labels { get; set; }
                public object? Anything { get; set; }
                public Node? Node { get; set; }
                public Code? Code { get; set; }
            }
            """);

        Assert.Equal("Page:Int32? Node?{Node.Name:String?}", Describe(List(result).Parameters.Single().QueryMembers!));
        Assert.Equal(
            [
                "SW2007 Items.List: 'wide.Sorts' is a collection of objects",
                "SW2007 Items.List: 'wide.Labels' is a dictionary",
                "SW2007 Items.List: 'wide.Anything' has a type without a known text",
                "SW2007 Items.List: 'wide.Node.Parent' is an object that contains itself",
                "SW2007 Items.List: 'wide.Code' has a type without a known text",
            ],
            result.Diagnostics.Where(d => d.Code == "SW2007").Select(d => $"{d.Code} {d.Subject}: {d.Message[..d.Message.IndexOf(',')]}"));
        Assert.All(result.Diagnostics.Where(d => d.Code == "SW2007"), d => Assert.EndsWith("so it is left out of the request. Bind its values as members of their own, or post JSON.", d.Message));
    }

    // ── The prefix ──

    [Fact]
    public void An_Explicit_Name_On_The_Parameter_Is_The_Prefix_Of_Every_Key()
    {
        var operation = List(Extract("[HttpGet] public ActionResult<Dto> List([FromQuery(Name = \"f\")] Filter filter) => default!;"));

        Assert.Equal(
            "filter(f.Text:String? f.Page:Int32 f.Order:Test.Order f.Since:DateTime? f.Tags:String[]? f.Orders:Test.Order[]? f.Sort?{f.Sort.Field:String? f.Sort.Order:Test.Order})",
            DescribeQuery(operation));
    }

    [Fact]
    public void Two_Objects_With_A_Common_Key_Both_Get_Their_Parameter_Name_As_Prefix()
    {
        var operation = List(Extract("[HttpGet] public ActionResult<Dto> List([FromQuery] Paging first, [FromQuery] Search second, [FromQuery] Sorting sorting) => default!;"));

        Assert.Equal(
            "first(first.Page:Int32? first.Size:Int32?) | second(second.Page:Int32? second.Size:Int32? second.Text:String?) | sorting(Field:String? Order:Test.Order)",
            DescribeQuery(operation));
    }

    [Fact]
    public void An_Object_With_The_Key_Of_A_Plain_Parameter_Gets_The_Prefix_Whatever_The_Case()
    {
        var operation = List(Extract("[HttpGet] public ActionResult<Dto> List([FromQuery] Paging paging, [FromQuery] int page, [FromQuery] Sorting sorting) => default!;"));

        Assert.Equal("paging(paging.Page:Int32? paging.Size:Int32?) | page | sorting(Field:String? Order:Test.Order)", DescribeQuery(operation));
    }

    [Fact]
    public void A_Plain_Parameters_Explicit_Name_Is_The_Key_That_Counts()
    {
        var operation = List(Extract("[HttpGet] public ActionResult<Dto> List([FromQuery] Paging paging, [FromQuery(Name = \"size\")] int count, [FromQuery] int page2) => default!;"));

        Assert.Equal("paging(paging.Page:Int32? paging.Size:Int32?) | count | page2", DescribeQuery(operation));
    }

    [Fact]
    public void A_Member_With_The_Parameters_Name_Needs_The_Prefix()
    {
        // "Sort=…" would be taken for the prefix of the parameter "sort".
        var operation = List(Extract("[HttpGet] public ActionResult<Dto> List([FromQuery] Term sort) => default!;"));

        Assert.Equal("sort(sort.Sort:String? sort.Limit:Int32?)", DescribeQuery(operation));
    }

    [Fact]
    public void A_Key_Of_Another_Object_That_Starts_With_The_Parameters_Name_Needs_The_Prefix()
    {
        // The filter would send "Sort.Field", and the parameter "sort" would take "Sort" for its
        // prefix. Both get theirs: no key of one is then under a name of the other.
        var operation = List(Extract(
            "[HttpGet] public ActionResult<Dto> List([FromQuery] Limits sort, [FromQuery] Filter filter, [FromQuery] Paging paging) => default!;",
            "public sealed class Limits { public int? Limit { get; set; } }"));

        Assert.Equal(
            "sort(sort.Limit:Int32?) | "
            + "filter(filter.Text:String? filter.Page:Int32 filter.Order:Test.Order filter.Since:DateTime? filter.Tags:String[]? filter.Orders:Test.Order[]? "
            + "filter.Sort?{filter.Sort.Field:String? filter.Sort.Order:Test.Order}) | "
            + "paging(paging.Page:Int32? paging.Size:Int32?)",
            DescribeQuery(operation));
    }

    // ── What is not a query object ──

    [Theory]
    [InlineData("[HttpGet] public ActionResult<Dto> List(Filter filter) => default!;")]
    [InlineData("[HttpPost] public ActionResult<Dto> List(Filter filter) => default!;")]
    [InlineData("[HttpPost] public ActionResult<Dto> List([FromBody] Filter filter) => default!;")]
    [InlineData("[HttpGet] public ActionResult<Dto> List([FromQuery] List<Sorting> sorts) => default!;")]
    [InlineData("[HttpGet] public ActionResult<Dto> List([FromQuery] Dictionary<string, string> labels) => default!;")]
    [InlineData("[HttpGet] public ActionResult<Dto> List([FromQuery] DateTime since, [FromQuery] Guid id, [FromQuery] Uri link) => default!;")]
    public void Only_An_Object_Under_An_Explicit_FromQuery_Is_Expanded(string action)
    {
        var operation = List(Extract(action));

        Assert.All(operation.Parameters, p => Assert.Null(p.QueryMembers));
    }
}
