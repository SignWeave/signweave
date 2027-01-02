using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #242: a parameter or member the backend requires through model binding is required in the
/// model, whatever its C# default. What the framework refuses is pinned by
/// <c>RequiredValueBindingTests</c> in the .NET generator's tests.
/// </summary>
public sealed class RequiredByBindingTests
{
    private static Model Extract(string action, string types = "", bool apiController = true)
    {
        var compilation = CompilationFixture.Build($$"""
            using System;
            using System.ComponentModel.DataAnnotations;
            using Microsoft.AspNetCore.Http;
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.AspNetCore.Mvc.ModelBinding;
            namespace Test;
            {{types}}
            public sealed class NeededAttribute : RequiredAttribute { }
            {{(apiController ? "[ApiController]" : "")}}
            [Route("items")] public class ItemsController : ControllerBase
            {
                {{action}}
            }
            public sealed class DerivedController : ItemsController
            {
                [HttpGet("o")] public override int Over(int page = 1) => 1;
            }
            """);
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));

        return SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Test",
            Target = "typescript",
        }).Model;
    }

    private const string Virtual = "[HttpGet(\"o\")] public virtual int Over([BindRequired] int page = 1) => 1;";

    private static RestParameter Parameter(string action, bool apiController = true)
        => Extract(action + Virtual, apiController: apiController).Rest.Single(r => r.Name == "Items").Operations.Single(o => o.Name == "Get").Parameters.Single();

    [Theory]
    [InlineData("[HttpGet] public int Get([BindRequired] int page = 1) => 1;")]
    [InlineData("[HttpGet] public int Get([FromQuery, BindRequired] string? q = null) => 1;")]
    [InlineData("[HttpGet] public int Get([Required] int page = 1) => 1;")]
    [InlineData("[HttpGet] public int Get([Required] int? page = 1) => 1;")]
    [InlineData("[HttpGet] public int Get([Required] string q = \"x\") => 1;")]
    [InlineData("[HttpGet] public int Get([Needed] string? q = null) => 1;")]
    [InlineData("[HttpGet] public int Get([FromHeader, BindRequired] int n = 1) => 1;")]
    [InlineData("[HttpGet(\"{page?}\")] public int Get([BindRequired] int page = 1) => 1;")]
    public void A_Parameter_With_BindRequired_Or_Required_Is_Required_Whatever_Its_Default(string action)
    {
        Assert.True(Parameter(action).IsRequired);
        // A plain controller runs the action with an invalid model state: the attribute says the same.
        Assert.True(Parameter(action, apiController: false).IsRequired);
    }

    [Theory]
    [InlineData("[HttpGet] public int Get(int page = 1) => 1;")]
    [InlineData("[HttpGet] public int Get(string q = \"x\") => 1;")]
    [InlineData("[HttpGet] public int Get([Range(1, 5)] int page = 1) => 1;")]
    [InlineData("[HttpGet] public int Get([BindNever] int page = 1) => 1;")]
    public void Without_Either_Attribute_The_Default_Makes_It_Optional(string action)
        => Assert.False(Parameter(action).IsRequired);

    [Fact]
    public void An_Overrides_Parameter_Has_The_Attribute_Of_The_Parameter_It_Overrides()
    {
        var model = Extract("[HttpGet] public int Get(int n) => 1;" + Virtual);

        Assert.True(model.Rest.Single(r => r.Name == "Derived").Operations.Single(o => o.Name == "Over").Parameters.Single().IsRequired);
    }

    private const string Types = """
        public class Filter
        {
            [BindRequired] public int Page { get; set; } = 1;
            [BindRequired] public string? Tag { get; set; }
            [BindNever] public int Hidden { get; set; } = 2;
            public int Size { get; set; } = 10;
        }
        public record Rec([BindRequired] int A = 1, [property: BindRequired] int B = 2, int C = 3);
        [BindRequired] public class Whole
        {
            public int A { get; set; } = 1;
            [BindNever] public int B { get; set; } = 2;
            [BindingBehavior(BindingBehavior.Optional)] public int C { get; set; } = 3;
        }
        public class Derived : Whole { public int D { get; set; } = 4; }
        public class Sheet
        {
            [BindRequired] public int Count { get; set; } = 1;
            public int Copies { get; set; } = 1;
        }
        """;

    private static string Fields(Model model, string type)
        => string.Join(" ", model.Types.OfType<RecordType>().Single(t => t.Name == type).Fields
            .Select(f => f.Name + (f.IsRequired ? "" : "?") + (f.IsExplicitlyRequired ? "!" : "")));

    [Theory]
    // name, "?" for a key a request may leave out, "!" for one the backend demands itself.
    // A member that is never bound is no field of a type that is only ever bound.
    [InlineData("Filter", "Page! Tag! Size?")]
    // The binder creates a record through its constructor and asks the parameter, not the property.
    [InlineData("Rec", "A! B? C?")]
    // On the class it is on every member that does not say otherwise, also on those of a derived class.
    [InlineData("Whole", "A! C?")]
    [InlineData("Derived", "D!")]
    public void A_Member_With_BindRequired_Is_Explicitly_Required_Whatever_Its_Initializer(string type, string expected)
    {
        var model = Extract(
            "[HttpGet] public int Get([FromQuery] Filter f, [FromQuery] Rec r, [FromQuery] Whole w, [FromQuery] Derived d) => 1;" + Virtual, Types);

        Assert.Equal(expected, Fields(model, type));
    }

    [Fact]
    public void A_Form_Field_With_BindRequired_Is_Required_Whatever_Its_Default()
    {
        var model = Extract(
            "[HttpPost] public int Get([FromForm] Sheet sheet, [FromForm, BindRequired] int pages = 1, [FromForm] int rows = 1, [Required] IFormFile? file = null) => 1;" + Virtual,
            Types);
        var form = model.Rest.Single(r => r.Name == "Items").Operations.Single(o => o.Name == "Get").Form!;

        Assert.Equal("count copies? pages rows? file", string.Join(" ", form.Fields.Select(f => f.Name + (f.IsRequired ? "" : "?"))));
        Assert.DoesNotContain(form.Fields, f => f.IsNullable);
    }

    [Fact]
    public void An_Explicitly_Required_Value_Is_Not_Nullable_Where_Model_Binding_Reads_It()
    {
        const string Nullables = """
            public class Paging
            {
                [Required] public int? Limit { get; set; }
                [BindRequired] public string? Tag { get; set; }
                public int? Skip { get; set; }
            }
            public class Sheet
            {
                [Required] public int? Count { get; set; }
                [BindRequired] public string? Title { get; set; }
                [BindNever] public string? Secret { get; set; }
                public int? Copies { get; set; }
            }
            """;
        var model = Extract(
            "[HttpPost] public int Get([FromQuery] Paging paging, [FromForm] Sheet sheet, [Required] int? page = 1, [FromHeader, BindRequired] string? tenant = null, int? skip = null) => 1;" + Virtual,
            Nullables);
        var operation = model.Rest.Single(r => r.Name == "Items").Operations.Single(o => o.Name == "Get");
        static string Flags(string name, bool required, bool nullable) => name + (required ? "" : "=") + (nullable ? "?" : "");

        Assert.Equal("paging page tenant skip=?", string.Join(" ", operation.Parameters.Select(p => Flags(p.Name, p.IsRequired, p.IsNullable))));
        Assert.Equal("Limit Tag Skip?", string.Join(" ", operation.Parameters[0].QueryMembers!.Select(m => Flags(m.Field, true, m.IsNullable))));
        Assert.Equal("count title copies=?", string.Join(" ", operation.Form!.Fields.Select(f => Flags(f.Name, f.IsRequired, f.IsNullable))));
        var paging = model.Types.OfType<RecordType>().Single(t => t.Name == "Paging");
        Assert.Equal("Limit Tag Skip=?", string.Join(" ", paging.Fields.Select(f => Flags(f.Name, f.IsRequired, f.IsNullable))));
    }

    private const string FlattenedBases = """
        public struct Coin { public int Cents { get; set; } }
        public class Span<T> { public T? Lo { get; set; } [BindNever] public T? Owner { get; set; } [BindRequired] public T? Key { get; set; } public int Count; }
        public class OfInt : Span<int> { public string? Note { get; set; } }
        public class OfText : Span<string> { public string? Note { get; set; } }
        public class Pair<T> { public T? Left { get; set; } public T? Right { get; set; } }
        public class OfCoin : Pair<Coin> { public string? Note { get; set; } }
        [SignWeave.ClientExclude] public class Hidden { public int Lo { get; set; } [BindNever] public int Owner { get; set; } [BindRequired] public string? Key { get; set; } }
        public class OfHidden : Hidden { public string? Note { get; set; } }

        public class PlainInt { public int Lo { get; set; } [BindNever] public int Owner { get; set; } [BindRequired] public int Key { get; set; } public int Count; public string? Note { get; set; } }
        public class PlainText { public string? Lo { get; set; } [BindNever] public string? Owner { get; set; } [BindRequired] public string? Key { get; set; } public int Count; public string? Note { get; set; } }
        public class PlainCoin { public Coin Left { get; set; } public Coin Right { get; set; } public string? Note { get; set; } }
        public class PlainHidden { public int Lo { get; set; } [BindNever] public int Owner { get; set; } [BindRequired] public string? Key { get; set; } public string? Note { get; set; } }
        """;

    /// <summary>
    /// A base that is no record of the client (a generic one, an excluded one) has its members in
    /// the record of the derived type. What model binding says about them belongs there (#477).
    /// </summary>
    [Theory]
    [InlineData("OfInt", "PlainInt", "Lo? Key! Note??")]
    [InlineData("OfText", "PlainText", "Lo?? Key! Note??")]
    [InlineData("OfCoin", "PlainCoin", "Note??")]
    [InlineData("OfHidden", "PlainHidden", "Lo? Key! Note??")]
    public void A_Member_From_A_Base_That_Is_No_Record_Is_Bound_As_One_Of_The_Type_Itself(string type, string plain, string expected)
    {
        foreach (var action in new[]
        {
            $"[HttpGet] public int Get([FromQuery] {type} a, [FromQuery] {plain} b) => 1;",
            $"[HttpPost] public int Get([FromForm] Form form) => 1; public class Form {{ public {type}? A {{ get; set; }} public {plain}? B {{ get; set; }} }}",
        })
        {
            var model = Extract(action + Virtual, FlattenedBases);
            string Read(string name) => string.Join(" ", model.Types.OfType<RecordType>().Single(t => t.Name == name).Fields.Where(f => f.IsReadByServer)
                .Select(f => f.Name + (f.IsRequired ? "" : "?") + (f.IsExplicitlyRequired ? "!" : "") + (f.IsNullable ? "?" : "")));

            Assert.Equal(expected, Read(plain));
            Assert.Equal(expected, Read(type));
        }
    }

    /// <summary>The record of a generic type is for every argument: its <c>T?</c> has no null where the key is demanded (#477).</summary>
    [Theory]
    [InlineData("DateOnly")]
    [InlineData("string")]
    [InlineData("int?")]
    public void A_Demanded_Member_Of_A_Type_Parameter_Has_No_Null(string argument)
    {
        var model = Extract(
            $"[HttpGet] public int Get([FromQuery] Need<{argument}> need) => 1;" + Virtual,
            "public class Need<T> { [BindRequired] public T? X { get; set; } [Required] public T? Y { get; set; } public T? Z { get; set; } }");

        Assert.Equal("X Y Z?", string.Join(" ", model.Types.OfType<RecordType>().Single(t => t.Name == "Need").Fields.Select(f => f.Name + (f.IsNullable ? "?" : ""))));
    }

    private const string Overridden = """
        public class Tenancy { [BindRequired] public virtual int? Tenant { get; set; } [BindNever] public virtual int? Secret { get; set; } public string? Note { get; set; } }
        public class UserTenancy : Tenancy { public override int? Tenant { get; set; } public override int? Secret { get; set; } public int? Id { get; set; } }
        public abstract class Period { [Required] public abstract DateOnly? From { get; set; } public abstract DateOnly? To { get; set; } }
        public class OrderPeriod : Period { public override DateOnly? From { get; set; } public override DateOnly? To { get; set; } }
        public class Sized { public virtual int? Size { get; set; } }
        public class Measured : Sized { [BindRequired] public override int? Size { get; set; } }
        public class Keyed { [BindRequired] public int? Key { get; set; } public string? Text { get; set; } }
        public class Loose : Keyed { public new int? Key { get; set; } }
        public class Named { [ModelBinder(Name = "q")] public virtual string? Search { get; set; } }
        public class Renamed : Named { public override string? Search { get; set; } }
        public class Free : Named { public new string? Search { get; set; } }
        """;

    /// <summary>
    /// Model binding sees a member once, as the class of the object has it: an override with the
    /// attributes of what it overrides, a hidden member never. The server's side is pinned by
    /// <c>OverriddenMemberRoundTripTests</c>.
    /// </summary>
    [Theory]
    [InlineData("UserTenancy", "tenant note?? id??", "Tenant Note? Id?")]
    [InlineData("OrderPeriod", "from to??", "From To?")]
    [InlineData("Sized", "size??", "Size?")]
    [InlineData("Measured", "size", "Size")]
    [InlineData("Keyed", "key text??", "Key Text?")]
    [InlineData("Loose", "key?? text??", "Key? Text?")]
    [InlineData("Renamed", "q??", "Search?")]
    [InlineData("Free", "search??", "Search?")]
    public void An_Overridden_Or_Hidden_Member_Is_Bound_Once_As_The_Class_Has_It(string type, string form, string query)
    {
        var model = Extract($"[HttpGet] public int Get([FromQuery] {type} bound) => 1; [HttpPost] public int Post([FromForm] {type} bound) => 1;" + Virtual, Overridden);
        var operations = model.Rest.Single(r => r.Name == "Items").Operations;

        Assert.Equal(query, string.Join(" ", operations.Single(o => o.Name == "Get").Parameters.Single().QueryMembers!.Select(m => m.Field + (m.IsNullable ? "?" : ""))));
        Assert.Equal(form, string.Join(" ", operations.Single(o => o.Name == "Post").Form!.Fields.Select(f => f.Name + (f.IsRequired ? "" : "?") + (f.IsNullable ? "?" : ""))));
    }

    /// <summary>
    /// A member that two records have as a field: what the attributes say is said of each by its
    /// own property. A hidden one is not bound, so its attributes say nothing until its class is.
    /// </summary>
    [Theory]
    [InlineData("UserTenancy", "Tenancy: Tenant! Note??", "UserTenancy: Tenant! Id??")]
    [InlineData("OrderPeriod", "Period: From! To??", "OrderPeriod: From! To??")]
    [InlineData("Measured", "Sized: Size??", "Measured: Size!")]
    [InlineData("Loose", "Keyed: Key?? Text??", "Loose: Key??")]
    [InlineData("Loose bound, [FromQuery] Keyed", "Keyed: Key! Text??", "Loose: Key??")]
    public void Each_Record_That_Has_The_Member_Says_What_Its_Own_Property_Does(string type, string below, string own)
    {
        var model = Extract($"[HttpGet] public int Get([FromQuery] {type} other) => 1;" + Virtual, Overridden);

        foreach (var expected in (string[])[below, own])
        {
            var record = model.Types.OfType<RecordType>().Single(t => t.Name == expected[..expected.IndexOf(':')]);
            Assert.Equal(expected, record.Name + ": " + string.Join(" ", record.Fields.Where(f => f.IsReadByServer)
                .Select(f => f.Name + (f.IsRequired ? "" : "?") + (f.IsExplicitlyRequired ? "!" : "") + (f.IsNullable ? "?" : ""))));
        }
    }

    /// <summary>
    /// <c>T Value</c> of a <c>Filter&lt;int?&gt;</c> is an <c>int?</c> in the client, so its null
    /// is asked for; the record of a class derived from it has an <c>int</c>.
    /// </summary>
    [Theory]
    [InlineData("Filter<int?>", "Filter", "Value? Maybe?", "Value Maybe")]
    [InlineData("Filter<string>", "Filter", "Value Maybe", "Value Maybe")]
    [InlineData("Filter<DateOnly>", "Filter", "Value Maybe", "Value Maybe")]
    [InlineData("FilterInt", "FilterInt", "Value Maybe", "Value Maybe")]
    public void A_Demanded_Member_Keeps_The_Null_Of_Its_Type_Argument(string type, string record, string members, string fields)
    {
        var model = Extract(
            $"[HttpGet] public int Get([FromQuery] {type} bound) => 1;" + Virtual,
            "public class Filter<T> { [Required] public T Value { get; set; } = default!; [BindRequired] public T? Maybe { get; set; } } public class FilterInt : Filter<int?> { }");
        var operation = model.Rest.Single(r => r.Name == "Items").Operations.Single(o => o.Name == "Get");

        Assert.Equal(members, string.Join(" ", operation.Parameters.Single().QueryMembers!.Select(m => m.Field + (m.IsNullable ? "?" : ""))));
        Assert.Equal(fields, string.Join(" ", model.Types.OfType<RecordType>().Single(t => t.Name == record).Fields.Select(f => f.Name + (f.IsNullable ? "?" : ""))));
    }

    [Fact]
    public void In_A_Json_Body_An_Override_Inherits_Required_But_Not_JsonRequired()
    {
        var model = Extract(
            "[HttpPost] public int Get(Draft draft) => 1;" + Virtual,
            """
            public class DraftBase { [Required] public virtual int? A { get; set; } [System.Text.Json.Serialization.JsonRequired] public virtual int? B { get; set; } }
            public class Draft : DraftBase { public override int? A { get; set; } public override int? B { get; set; } }
            """);

        Assert.Equal("A! B?", Fields(model, "Draft"));
    }

    [Fact]
    public void In_A_Json_Body_BindRequired_And_BindNever_Mean_Nothing()
    {
        const string Body = """
            public class Draft
            {
                [BindRequired] public int A { get; set; } = 1;
                [BindNever] public int B { get; set; } = 2;
                [Required] public int? C { get; set; }
            }
            """;
        var body = Extract("[HttpPost] public int Get(Draft draft) => 1;" + Virtual, Body);
        Assert.Equal("A? B? C!", Fields(body, "Draft"));
        Assert.True(body.Types.OfType<RecordType>().Single(t => t.Name == "Draft").Fields.Single(f => f.Name == "C").IsNullable);

        // A type that is a body in one operation and a query object in another has one field
        // for both: the stricter statement holds, and the serializer reads the member that is never bound.
        var both = Extract("[HttpPost] public int Get(Draft draft) => 1; [HttpGet(\"q\")] public int Query([FromQuery] Draft draft) => 1;" + Virtual, Body);
        Assert.Equal("A! B? C!", Fields(both, "Draft"));
    }
}
