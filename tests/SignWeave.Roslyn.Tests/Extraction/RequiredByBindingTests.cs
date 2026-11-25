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
            IrVersion = "0.1.0",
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
