using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #262: a member of a value type that is not nullable is optional in a type that is only bound
/// from a query or a form, since model binding leaves it at its default without the key. What
/// the framework does is pinned by <c>MissingMemberBindingTests</c> in the .NET generator's tests.
/// </summary>
public sealed class BoundDefaultTests
{
    private const string Types = """
        public class Filter
        {
            public bool Descending { get; init; }
            public int Page { get; set; }
            public Order By { get; set; }
            [Required] public int Size { get; set; }
            [JsonRequired] public int Skip { get; set; }
            [BindRequired] public int Must { get; set; }
            public required int Count { get; set; }
            public string Text { get; set; }
            public int? Limit { get; set; }
            public Inner Nested { get; set; } = new();
        }
        public class Inner { public int Depth { get; set; } }
        public record Paging(int Page, int Size = 10);
        public class Shared { public int Count { get; set; } }
        public class Wrapper { public Shared Shared { get; set; } = new(); }
        public class Sheet
        {
            public int Copies { get; set; }
            [Required] public bool Color { get; set; }
            [BindRequired] public int Count { get; set; }
            public string Title { get; set; }
        }
        public class SheetBody { public int Copies { get; set; } }
        public enum Order { Asc, Desc }
        """;

    private const string Actions = """
        [HttpGet("filter")] public int Filtered([FromQuery] Filter filter) => 1;
        [HttpGet("paging")] public int Paged([FromQuery] Paging paging) => 1;
        [HttpGet("shared")] public int Queried([FromQuery] Shared shared) => 1;
        [HttpPost("shared")] public int Posted(Wrapper wrapper) => 1;
        [HttpPost("sheet")] public int Printed([FromForm] Sheet sheet) => 1;
        [HttpPost("sheet-body")] public int Uploaded([FromForm] SheetBody sheet) => 1;
        [HttpPut("sheet-body")] public int Replaced(SheetBody sheet) => 1;
        """;

    private static Model Extract()
    {
        var compilation = CompilationFixture.Build($$"""
            #pragma warning disable CS8618
            using System.ComponentModel.DataAnnotations;
            using System.Text.Json.Serialization;
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.AspNetCore.Mvc.ModelBinding;
            namespace Test;
            {{Types}}
            [ApiController, Route("items")] public class ItemsController : ControllerBase
            {
                {{Actions}}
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

    private static readonly Lazy<Model> Model = new(Extract);

    /// <summary>The fields of a record as <c>name</c>, with <c>!</c> behind a required one.</summary>
    private static string[] Fields(string record)
        => Model.Value.Types.OfType<RecordType>().Single(t => t.Id.Value == "Test." + record).Fields
            .Select(f => f.Name + (f.IsRequired ? "!" : ""))
            .ToArray();

    private static string[] FormFields(string operation)
        => Model.Value.Rest.Single().Operations.Single(o => o.Name == operation).Form!.Fields
            .Select(f => f.Name + (f.IsRequired ? "!" : ""))
            .ToArray();

    [Fact]
    public void A_Value_Of_A_Query_Object_Is_Optional_Unless_BindRequired_Or_Required_Says_Otherwise()
    {
        // [Required] and [JsonRequired] refuse nothing there; a text that may not be null, the
        // required modifier and [BindRequired] stay required.
        Assert.Equal(
            ["Descending", "Page", "By", "Size", "Skip", "Must!", "Count!", "Text!", "Limit", "Nested"],
            Fields("Filter"));
        Assert.False(Model.Value.Types.OfType<RecordType>().Single(t => t.Id.Value == "Test.Filter").Fields.Single(f => f.Name == "Size").IsExplicitlyRequired);
    }

    [Fact]
    public void A_Nested_Object_And_A_Positional_Record_Are_Bound_The_Same_Way()
    {
        Assert.Equal(["Depth"], Fields("Inner"));
        Assert.Equal(["Page", "Size"], Fields("Paging"));
    }

    [Fact]
    public void A_Type_That_Is_A_Json_Body_Somewhere_Stays_Strict_Everywhere()
    {
        // Shared is a query object and, inside Wrapper, part of a JSON body.
        Assert.Equal(["Count!"], Fields("Shared"));
    }

    [Fact]
    public void A_Value_Of_A_Form_Is_Optional_Unless_BindRequired_Says_Otherwise()
    {
        Assert.Equal(["copies", "color", "count!", "title!"], FormFields("Printed"));
        // A DTO that is a JSON body as well keeps the serializer's statement.
        Assert.Equal(["copies!"], FormFields("Uploaded"));
    }
}
