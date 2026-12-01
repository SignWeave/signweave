using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #274: an initializer that is the null-forgiving default of a reference type that may not be
/// null (<c>= default!</c>, <c>= null!</c>) leaves the member null, and <c>[ApiController]</c>
/// refuses a request without its key in a JSON body, a query object and a form alike. So such an
/// initializer does not make the member optional; one that gives a value (<c>= ""</c>,
/// <c>= new()</c>, <c>= []</c>) does. What the framework does is pinned by
/// <c>NullForgivingBindingTests</c> in the .NET generator's tests.
/// </summary>
public sealed class NullForgivingInitializerTests
{
    private const string Members = """
        public string TextNone { get; set; }
        public string TextDefault { get; set; } = default!;
        public string TextNull { get; init; } = null!;
        public string TextTypedDefault { get; set; } = default(string)!;
        public string TextParenthesized { get; set; } = (null!);
        public string TextEmpty { get; set; } = "";
        public string TextStringEmpty { get; set; } = string.Empty;
        public string? NullableDefault { get; set; } = default;
        public Inner ObjectDefault { get; set; } = default!;
        public Inner ObjectNew { get; set; } = new();
        public List<int> ListNull { get; set; } = null!;
        public List<int> ListEmpty { get; set; } = [];
        public int NumberDefault { get; set; } = default!;
        """;

    private static Model Extract()
    {
        var compilation = CompilationFixture.Build($$"""
            #pragma warning disable CS8618
            using System.Collections.Generic;
            using Microsoft.AspNetCore.Mvc;
            namespace Test;
            public class Inner { public int A { get; set; } }
            public class Filter { {{Members}} }
            public class Sheet { {{Members}} }
            public class Note { {{Members}} }
            public record Positional(string Text = default!, int Y = 0);
            [ApiController, Route("items")] public class ItemsController : ControllerBase
            {
                [HttpGet("filter")] public int Filtered([FromQuery] Filter filter) => 1;
                [HttpPost("sheet")] public int Printed([FromForm] Sheet sheet) => 1;
                [HttpPost("note")] public int Noted(Note note) => 1;
                [HttpPost("positional")] public int Placed(Positional positional) => 1;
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

    private static readonly string[] Expected =
    [
        "TextNone!", "TextDefault!", "TextNull!", "TextTypedDefault!", "TextParenthesized!", "TextEmpty", "TextStringEmpty", "NullableDefault",
        "ObjectDefault!", "ObjectNew", "ListNull!", "ListEmpty", "NumberDefault",
    ];

    [Theory]
    [InlineData("Filter")]
    [InlineData("Note")]
    public void A_Null_Forgiving_Default_Leaves_A_Reference_Required(string record)
        => Assert.Equal(Expected, Fields(record));

    [Fact]
    public void A_Form_Field_With_A_Null_Forgiving_Default_Is_Required()
    {
        var fields = Model.Value.Rest.Single().Operations.Single(o => o.Name == "Printed").Form!.Fields
            .ToDictionary(f => f.Name, f => f.IsRequired);

        Assert.True(fields["textDefault"]);
        Assert.True(fields["textNull"]);
        Assert.False(fields["textEmpty"]);
        Assert.False(fields["listEmpty"]);
        Assert.False(fields["numberDefault"]);
    }

    [Fact]
    public void A_Positional_Parameter_With_A_Null_Forgiving_Default_Stays_Optional()
    {
        // The server reads a record's parameter with a default as optional, whatever the default
        // is: a request without the key gets null (NullForgivingBindingTests).
        Assert.Equal(["Text", "Y"], Fields("Positional"));
    }
}
