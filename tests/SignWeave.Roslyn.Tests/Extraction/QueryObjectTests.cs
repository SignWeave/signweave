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
    private static ExtractionResult Extract(string actions, string types = "", string target = "typescript")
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
            Target = target,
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
        MapTypeRef m => $"{{{Describe(m.Key)}:{Describe(m.Value)}}}",
        _ => "?",
    };

    private static string DescribeQuery(RestOperation operation)
        => string.Join(" | ", operation.Parameters.Select(p => p.QueryMembers is { } members
            ? $"{p.Name}({Describe(members)})"
            : p.BinderName is { } key ? $"{p.Name}[{key}]" : p.Name));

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
                public Dictionary<string, Sorting>? Groups { get; set; }
                public object? Anything { get; set; }
                public Node? Node { get; set; }
                public Code? Code { get; set; }
            }
            """);

        // A dictionary of values is sent as numbered pairs (#290); one of objects is not. A type
        // that parses itself is its text (#315).
        Assert.Equal("Page:Int32? Labels:{String:String}? Node?{Node.Name:String?} Code:String?", Describe(List(result).Parameters.Single().QueryMembers!));
        Assert.Equal(
            [
                "SW2007 Items.List: 'wide.Sorts' is a collection of objects",
                "SW2007 Items.List: 'wide.Groups' is a dictionary whose keys or values are objects",
                "SW2007 Items.List: 'wide.Anything' has a type without a known text",
                "SW2007 Items.List: 'wide.Node.Parent' is an object that contains itself",
            ],
            result.Diagnostics.Where(d => d.Code == "SW2007").Select(d => $"{d.Code} {d.Subject}: {d.Message[..d.Message.IndexOf(',')]}"));
        Assert.All(result.Diagnostics.Where(d => d.Code == "SW2007"), d => Assert.EndsWith("so it is left out of the request. Bind its values as members of their own, or post JSON.", d.Message));
    }

    // ── A type that parses itself (#315) ──

    private const string TextTypes = """
        [TypeConverter(typeof(StringConverter))] public sealed class Code { public string? Value { get; set; } }
        public sealed class Box { public Code? Code { get; set; } }
        public sealed class Bound { public Code? Code { get; set; } public Box In { get; set; } = new(); public int Page { get; set; } }
        public sealed class Both { public Code? Code { get; set; } public int Page { get; set; } }
        public sealed class Echoed { public Code? Code { get; set; } public int Page { get; set; } }
        """;

    private const string TextActions = """
        [HttpGet("bound")] public ActionResult<Dto> FindBound([FromQuery] Bound bound) => default!;
        [HttpGet("both")] public ActionResult<Dto> FindBoth([FromQuery] Both both) => default!;
        [HttpPost("both")] public ActionResult<Dto> SaveBoth(Both both) => default!;
        [HttpGet("echoed")] public ActionResult<Echoed> FindEchoed([FromQuery] Echoed echoed) => default!;
        """;

    private static FieldShape Field(ExtractionResult result, string record, string field)
        => result.Model.Types.OfType<RecordType>().Single(r => r.Name == record).Fields.Single(f => f.Name == field);

    private static RestOperation Operation(ExtractionResult result, string name) => result.Model.Rest.Single().Operations.Single(o => o.Name == name);

    [Fact]
    public void A_Member_That_Parses_Itself_Is_Sent_As_A_String_Under_Its_Key_Also_Inside_An_Object()
    {
        var result = Extract(TextActions, TextTypes);

        Assert.Equal("Code:String? In{In.Code:String?} Page:Int32", Describe(Operation(result, "FindBound").Parameters.Single().QueryMembers!));
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SW2007");

        // Only bound: the request shape has an optional string, and the record's type is gone.
        foreach (var (record, name) in new[] { ("Bound", "Code"), ("Box", "Code") })
        {
            var field = Field(result, record, name);
            Assert.True(field.IsSentAsText && field.IsReadByServer && !field.IsRequired);
            Assert.Equal(new PrimitiveRef(PrimitiveKind.String), field.Type);
        }
        // Where nothing else uses it, the type that parses itself is not part of the model.
        var alone = Extract("""[HttpGet("bound")] public ActionResult<Dto> FindBound([FromQuery] Bound bound) => default!;""", TextTypes);
        Assert.DoesNotContain(alone.Model.Types, t => t.Name == "Code");
    }

    [Fact]
    public void A_Record_That_Is_Json_Or_Received_As_Well_Keeps_The_Object_Where_The_Json_Has_It()
    {
        var result = Extract(TextActions, TextTypes);

        // A JSON body as well: the field is the record's; the query sends the string.
        Assert.False(Field(result, "Both", "Code").IsSentAsText);
        Assert.Equal("Code", ((NamedTypeRef)Field(result, "Both", "Code").Type).Target.Value.Split('.')[^1]);
        Assert.Equal("Code:String? Page:Int32", Describe(Operation(result, "FindBoth").Parameters.Single().QueryMembers!));
        // A response as well: the request shape has the string, the response shape the record.
        Assert.True(Field(result, "Echoed", "Code").IsSentAsText);
        Assert.IsType<NamedTypeRef>(Field(result, "Echoed", "Code").Type);
    }

    [Fact]
    public void The_Dotnet_Client_Leaves_Out_What_Its_One_Record_Holds_As_An_Object()
    {
        var result = Extract(TextActions, TextTypes, target: "dotnet");

        Assert.Equal("Code:String? In{In.Code:String?} Page:Int32", Describe(Operation(result, "FindBound").Parameters.Single().QueryMembers!));
        Assert.True(Field(result, "Bound", "Code").IsSentAsText);
        Assert.Equal("Page:Int32", Describe(Operation(result, "FindBoth").Parameters.Single().QueryMembers!));
        Assert.Equal("Page:Int32", Describe(Operation(result, "FindEchoed").Parameters.Single().QueryMembers!));
        Assert.False(Field(result, "Echoed", "Code").IsSentAsText);
        Assert.Equal(
            [
                "SW2007 Items.FindBoth: 'both.Code' … which a JSON payload has as an object",
                "SW2007 Items.FindEchoed: 'echoed.Code' … which a response has as an object",
            ],
            result.Diagnostics.Where(d => d.Code == "SW2007")
                .Select(d => $"{d.Code} {d.Subject}: {d.Message[..d.Message.IndexOf(' ')]} … {d.Message[d.Message.IndexOf("which a", StringComparison.Ordinal)..d.Message.IndexOf(", so", StringComparison.Ordinal)]}")
                .Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_Member_New_To_The_Request_Is_Added_And_One_The_Server_Demands_Is_Required()
    {
        var result = Extract(
            """
            [HttpGet("demands")] public ActionResult<Dto> FindDemands([FromQuery] Demands demands) => default!;
            [HttpGet("labeled")] public ActionResult<Dto> FindLabeled([FromQuery] Labeled labeled) => default!;
            """,
            TextTypes + """
            public sealed class Demands
            {
                [BindRequired] public Code? Bound { get; set; }
                [System.ComponentModel.DataAnnotations.Required] public Code? Marked { get; set; }
                public Code Plain { get; set; }
                public Code? Free { get; set; }
                public Code Given { get; set; } = new();
                public List<Code>? Codes { get; set; }
                [BindRequired] public List<Code>? MustCodes { get; set; }
            }
            public sealed class LabelConverter : TypeConverter { }
            [TypeConverter(typeof(LabelConverter))] public class LabelBase { public string? Text { get; set; } }
            public sealed class Label : LabelBase { }
            public sealed class Labeled { public Label? Label { get; set; } }
            """);

        // The server refuses a request without these: they are required, and so not added.
        foreach (var name in new[] { "Bound", "Marked", "Plain", "MustCodes" })
            Assert.True(Field(result, "Demands", name) is { IsSentAsText: true, IsRequired: true, IsExplicitlyRequired: true, IsAddedForText: false }, name);
        // Earlier versions did not send these: they are optional and added.
        foreach (var name in new[] { "Free", "Given", "Codes" })
            Assert.True(Field(result, "Demands", name) is { IsSentAsText: true, IsRequired: false, IsAddedForText: true }, name);
        Assert.Equal(new PrimitiveRef(PrimitiveKind.String), Assert.IsType<ListTypeRef>(Field(result, "Demands", "Codes").Type).Element);
        // A converter only the base class declares: earlier versions sent the member as an
        // object, so it keeps its place.
        Assert.True(Field(result, "Labeled", "Label") is { IsSentAsText: true, IsAddedForText: false });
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

        // The key "size" is the one the clients send for "count" (#209), so it is the one that collides.
        Assert.Equal("paging(paging.Page:Int32? paging.Size:Int32?) | count[size] | page2", DescribeQuery(operation));
    }

    [Fact]
    public void A_Plain_Parameters_Own_Name_Does_Not_Count_When_It_Has_An_Explicit_One()
    {
        var operation = List(Extract("[HttpGet] public ActionResult<Dto> List([FromQuery] Paging paging, [FromQuery(Name = \"p\")] int page) => default!;"));

        Assert.Equal("paging(Page:Int32? Size:Int32?) | page[p]", DescribeQuery(operation));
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

    [Theory]
    // The binder reads these members from the query although no client sends them: one a flat
    // query cannot carry, and one the client's type does not have.
    [InlineData("public sealed class Hidden { public string? Name { get; set; } public object? V { get; set; } }")]
    [InlineData("public sealed class Hidden { public string? Name { get; set; } [JsonIgnore] public string? V { get; set; } }")]
    [InlineData("public sealed class Hidden { public string? Name { get; set; } public List<Sorting>? V { get; set; } }")]
    [InlineData("public sealed class Inner { public string? W { get; set; } } public sealed class Hidden { public string? Name { get; set; } [JsonIgnore] public Inner? V { get; set; } }")]
    public void A_Key_The_Binder_Reads_For_A_Member_That_Is_Not_Sent_Counts_For_The_Prefix(string types)
    {
        var operation = List(Extract("[HttpGet] public ActionResult<Dto> List([FromQuery] Hidden f, [FromQuery] string? v = null) => default!;", types));

        Assert.Equal("f(f.Name:String?) | v", DescribeQuery(operation));
    }

    [Theory]
    // A framework type model binding reads from one text is one value of the query (#302). The
    // client has no definition for it, so the member is the any-type, which the caller fills
    // with its text. Before, such a member was left out with SW2007.
    [InlineData("Version?", "Object?")]
    [InlineData("System.Net.IPAddress?", "Object?")]
    [InlineData("DayOfWeek?", "Object?")]
    [InlineData("List<DayOfWeek>?", "Object[]?")]
    [InlineData("char?", "Object?")]
    public void A_Framework_Type_Read_From_One_Text_Is_A_Value_Of_The_Query(string type, string described)
    {
        var operation = List(Extract("[HttpGet] public ActionResult<Dto> List([FromQuery] Hidden f) => default!;",
            $"public sealed class Hidden {{ public string? Name {{ get; set; }} public {type} V {{ get; set; }} }}"));

        Assert.Equal($"f(Name:String? V:{described})", DescribeQuery(operation));
    }

    [Theory]
    // #294: an object that `= new()` creates is required where the server refuses the request
    // without a key inside it (NestedMemberBindingTests), and optional where it does not.
    [InlineData("public sealed class Inner { public string Name { get; set; } }", "= new();", true)]
    [InlineData("public sealed class Leaf { public string Name { get; set; } } public sealed class Inner { public Leaf Leaf { get; set; } = new(); }", "= new();", true)]
    [InlineData("public sealed class Inner { [System.ComponentModel.DataAnnotations.Required] public int? N { get; set; } }", "= new();", true)]
    [InlineData("public sealed class Inner { [BindRequired] public int B { get; set; } }", "= new();", false)]
    [InlineData("public sealed class Inner { public string Name { get; set; } = \"x\"; }", "= new();", false)]
    [InlineData("public sealed class Inner { public required string Name { get; set; } }", "= new() { Name = \"\" };", false)]
    [InlineData("public sealed record Inner(string Name);", "= new(\"a\");", false)]
    public void An_Object_Its_Initializer_Creates_Is_Required_Where_The_Server_Demands_A_Key_Inside(string types, string initializer, bool required)
    {
        var result = Extract("[HttpGet] public ActionResult<Dto> List([FromQuery] Outer o) => default!;",
            types + " public sealed class Outer { public Inner In { get; set; } " + initializer + " public string? Note { get; set; } }");

        var outer = result.Model.Types.OfType<RecordType>().Single(t => t.Id.Value == "Test.Outer");
        Assert.Equal(required, outer.Fields.Single(f => f.Name == "In").IsRequired);
    }

    [Theory]
    // #294: where the record is a JSON body as well, it stays required: the server refuses the
    // body without the member's own demanded member too. Where a hub uses the record, directly
    // or inside another one, it stays as it was: SignalR does not refuse such an argument.
    [InlineData("[HttpPost] public ActionResult<Dto> Post([FromBody] Outer o) => default!;", "", true)]
    [InlineData("", "public sealed class OuterHub : Microsoft.AspNetCore.SignalR.Hub { public System.Threading.Tasks.Task Send(Outer o) => System.Threading.Tasks.Task.CompletedTask; }", false)]
    [InlineData("", "public sealed class Wrap { public Outer? O { get; set; } } public sealed class WrapHub : Microsoft.AspNetCore.SignalR.Hub { public System.Threading.Tasks.Task Send(Wrap w) => System.Threading.Tasks.Task.CompletedTask; }", false)]
    public void An_Object_Its_Initializer_Creates_Is_Required_Unless_A_Hub_Uses_Its_Record(string action, string types, bool required)
    {
        var result = Extract("[HttpGet] public ActionResult<Dto> List([FromQuery] Outer o) => default!; " + action,
            "public sealed class Inner { public string Name { get; set; } } public sealed class Outer { public Inner In { get; set; } = new(); } " + types);

        var outer = result.Model.Types.OfType<RecordType>().Single(t => t.Id.Value == "Test.Outer");
        Assert.Equal(required, outer.Fields.Single(f => f.Name == "In").IsRequired);
    }

    [Theory]
    // #294: a member a query object leaves out is no part of the type of an object that is only
    // bound: the client's type does not ask for what it does not send.
    [InlineData("public System.Collections.Generic.List<Sorting>? V { get; set; }")]
    [InlineData("public Hidden? V { get; set; }")]
    [InlineData("[FromHeader] public string? V { get; set; }")]
    public void A_Member_That_Is_Not_Sent_Is_No_Part_Of_A_Type_That_Is_Only_Bound(string member)
    {
        var result = Extract("[HttpGet] public ActionResult<Dto> List([FromQuery] Hidden f) => default!;",
            "public sealed class Hidden { public string? Name { get; set; } " + member + " }");

        var hidden = result.Model.Types.OfType<RecordType>().Single(t => t.Id.Value == "Test.Hidden");
        Assert.Equal(["Name"], hidden.Fields.Where(f => f.IsReadByServer).Select(f => f.Name));
        Assert.Contains(result.Diagnostics, d => d.Code == "SW2007" && d.Message.StartsWith("'f.V'", StringComparison.Ordinal));
    }

    [Theory]
    // The binder does not read these from the query, so their keys are free.
    [InlineData("public sealed class Hidden { public string? Name { get; set; } [BindNever] public string? V { get; set; } }")]
    [InlineData("public sealed class Hidden { public string? Name { get; set; } public string? V { get; } }")]
    [InlineData("public sealed class Hidden { public string? Name { get; set; } [JsonIgnore, FromHeader] public string? V { get; set; } }")]
    public void A_Key_The_Binder_Does_Not_Read_Does_Not_Count_For_The_Prefix(string types)
    {
        var operation = List(Extract("[HttpGet] public ActionResult<Dto> List([FromQuery] Hidden f, [FromQuery] string? v = null) => default!;", types));

        Assert.Equal("f(Name:String?) | v", DescribeQuery(operation));
    }

    // ── Shapes of the object ──

    [Fact]
    public void A_Positional_Records_Parameter_Is_Asked_For_The_Name_Not_Its_Property()
    {
        var parameter = List(Extract(
            "[HttpGet] public ActionResult<Dto> List([FromQuery] Named named) => default!;",
            """
            public sealed record Named([property: FromQuery(Name = "q")] string? Search, [FromQuery(Name = "p")][property: FromQuery(Name = "page")] int? Page = null)
            {
                [FromQuery(Name = "t")] public string? Tag { get; init; }
            }
            """)).Parameters.Single();

        // Search and Page are set through the constructor, Tag through its setter.
        Assert.Equal("Search:String? p:Int32? t:String?", Describe(parameter.QueryMembers!));
    }

    [Fact]
    public void A_Record_With_A_Constructor_Without_Parameters_Is_Read_By_Its_Properties()
    {
        var parameter = List(Extract(
            "[HttpGet] public ActionResult<Dto> List([FromQuery] Named named) => default!;",
            """
            public sealed record Named([property: FromQuery(Name = "q")] string? Search, [FromQuery(Name = "p")] int? Page = null)
            {
                public Named() : this((string?)null) { }
            }
            """)).Parameters.Single();

        Assert.Equal("q:String? Page:Int32?", Describe(parameter.QueryMembers!));
    }

    [Fact]
    public void A_Struct_Member_Is_Left_Out_With_A_Warning()
    {
        var result = Extract(
            "[HttpGet] public ActionResult<Dto> List([FromQuery] Place place) => default!;",
            """
            public struct Point { public int X { get; set; } public int Y { get; set; } }
            public readonly record struct Size(int Width, int Height);
            public sealed class Place { public string? Name { get; set; } public Point At { get; set; } public Point? Maybe { get; set; } public Size Size { get; set; } }
            """);

        Assert.Equal("Name:String?", Describe(List(result).Parameters.Single().QueryMembers!));
        Assert.Equal(
            [
                "Items.List: 'place.At' is a struct, whose members model binding does not set, so it is left out of the request. Make it a class or a record class.",
                "Items.List: 'place.Maybe' is a struct, whose members model binding does not set, so it is left out of the request. Make it a class or a record class.",
                "Items.List: 'place.Size' is a struct, whose members model binding does not set, so it is left out of the request. Make it a class or a record class.",
            ],
            result.Diagnostics.Where(d => d.Code == "SW2007").Select(d => $"{d.Subject}: {d.Message}"));
    }

    [Theory]
    [InlineData("Point point")]
    [InlineData("Point? point")]
    public void A_Struct_As_The_Object_Itself_Sends_Nothing_And_Is_Reported(string parameter)
    {
        var result = Extract(
            $"[HttpGet] public ActionResult<Dto> List([FromQuery] {parameter}, [FromQuery] int x) => default!;",
            "public struct Point { public int X { get; set; } public int Y { get; set; } }");

        // A query object without members: nothing is sent for it, and its keys claim nothing.
        Assert.Equal("point() | x", DescribeQuery(List(result)));
        Assert.Equal(
            ["Items.List: 'point' is a struct, which model binding cannot bind from a query: the action fails, so it is left out of the request. Make it a class or a record class."],
            result.Diagnostics.Where(d => d.Code == "SW2007").Select(d => $"{d.Subject}: {d.Message}"));
    }

    private const string NoConstructor =
        "has no constructor model binding can use: the action fails, so it is left out of the request. "
        + "Give it a constructor without parameters, or make it a record with one constructor.";

    [Theory]
    // A record with two constructors that have parameters: the binder cannot choose.
    [InlineData("public sealed record Odd(string? Search, int Page) { public Odd(string? search) : this(search, 3) { } }")]
    // A class that is no record needs a constructor without parameters.
    [InlineData("public sealed class Odd { public Odd(string? search) { Search = search; } public string? Search { get; set; } }")]
    [InlineData("public sealed class Odd { private Odd() { } public string? Search { get; set; } }")]
    public void An_Object_The_Binder_Cannot_Create_Sends_Nothing_And_Is_Reported(string type)
    {
        var result = Extract("[HttpGet] public ActionResult<Dto> List([FromQuery] Odd odd, [FromQuery] string? search = null) => default!;", type);

        Assert.Equal("odd() | search", DescribeQuery(List(result)));
        Assert.Equal(["Items.List: 'odd' " + NoConstructor], result.Diagnostics.Where(d => d.Code == "SW2007").Select(d => $"{d.Subject}: {d.Message}"));
    }

    [Theory]
    [InlineData("public sealed class Fine { public Fine() { } public Fine(string? search) { Search = search; } public string? Search { get; set; } }")]
    [InlineData("public sealed record Fine(string? Search) { public Fine() : this((string?)null) { } public Fine(int x) : this(\"a\") { } }")]
    [InlineData("public sealed record Fine(string? Search);")]
    [InlineData("public sealed class Fine { public string? Search { get; set; } }")]
    public void An_Object_With_A_Constructor_The_Binder_Can_Use_Is_Expanded(string type)
    {
        var result = Extract("[HttpGet] public ActionResult<Dto> List([FromQuery] Fine fine) => default!;", type);

        Assert.Equal("fine(Search:String?)", DescribeQuery(List(result)));
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SW2007");
    }

    [Fact]
    public void A_Member_The_Binder_Cannot_Create_Is_Left_Out_With_A_Warning()
    {
        // The binder fails as soon as a key is under the member, so none is sent; and the key
        // counts for the prefix, so that no other parameter's key is under it either.
        var result = Extract(
            "[HttpGet] public ActionResult<Dto> List([FromQuery] Holder holder, [FromQuery] string? inner = null) => default!;",
            """
            public sealed record Odd(string? Search, int Page) { public Odd(string? search) : this(search, 3) { } }
            public sealed class Holder { public string? Name { get; set; } public Odd? Inner { get; set; } }
            """);

        Assert.Equal("holder(holder.Name:String?) | inner", DescribeQuery(List(result)));
        Assert.Equal(["Items.List: 'holder.Inner' " + NoConstructor], result.Diagnostics.Where(d => d.Code == "SW2007").Select(d => $"{d.Subject}: {d.Message}"));
    }

    [Fact]
    public void A_Member_With_A_Binding_Source_Of_Its_Own_Is_Left_Out_With_A_Warning()
    {
        var result = Extract(
            "[HttpGet(\"{region}\")] public ActionResult<Dto> List([FromQuery] Scoped scoped) => default!;",
            """
            public sealed class Scoped
            {
                public string? Name { get; set; }
                [FromHeader(Name = "X-Tenant")] public string? Tenant { get; set; }
                [FromRoute] public string? Region { get; set; }
                [FromForm] public string? Field { get; set; }
                [FromBody] public string? Body { get; set; }
                [FromServices] public string? Service { get; set; }
                [FromQuery(Name = "n")] public int? Number { get; set; }
            }
            """);

        Assert.Equal("Name:String? n:Int32?", Describe(List(result).Parameters.Single().QueryMembers!));
        Assert.Equal(
            [
                "'scoped.Tenant' is bound from a header, not from the query",
                "'scoped.Region' is bound from the route, not from the query",
                "'scoped.Field' is bound from a form, not from the query",
                "'scoped.Body' is bound from the body, not from the query",
                "'scoped.Service' is bound from the services, not from the query",
            ],
            result.Diagnostics.Where(d => d.Code == "SW2007").Select(d => d.Message[..d.Message.IndexOf(',', d.Message.IndexOf(',') + 1)]));
        Assert.All(
            result.Diagnostics.Where(d => d.Code == "SW2007"),
            d => Assert.EndsWith("so it is left out of the request. The generated client has no parameter for it.", d.Message));
    }

    [Fact]
    public void A_Byte_Array_Member_Is_One_Value()
    {
        var parameter = List(Extract(
            "[HttpGet] public ActionResult<Dto> List([FromQuery] Blob blob) => default!;",
            "public sealed class Blob { public byte[]? Data { get; set; } }")).Parameters.Single();

        // One value (#171), not a collection of bytes.
        Assert.Equal("Data:Bytes?", Describe(parameter.QueryMembers!));
    }

    // ── What is not a query object ──

    [Theory]
    // Without an attribute [ApiController] reads an object from the body, on every HTTP method (#172).
    [InlineData("[HttpDelete] public ActionResult<Dto> List(Filter filter) => default!;")]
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
