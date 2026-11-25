using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #246: a response arm says whether its body may be <c>null</c>
/// (<see cref="RestResponse.IsBodyNullable"/>), from the action's return type: a nullable value
/// type, an annotated reference type, and a reference type of code without nullable
/// annotations, through <c>Task</c>, <c>ActionResult&lt;T&gt;</c> and the typed results.
/// </summary>
public sealed class NullableResponseTests
{
    private static readonly Lazy<ExtractionResult> Extraction = new(() =>
    {
        var compilation = CompilationFixture.Build("""
            using System.Collections.Generic;
            using System.IO;
            using System.Threading.Tasks;
            using Microsoft.AspNetCore.Http;
            using Microsoft.AspNetCore.Http.HttpResults;
            using Microsoft.AspNetCore.Mvc;

            namespace Test;

            public sealed record Item(int Id);

            [Route("a")]
            public sealed class AController : ControllerBase
            {
                [HttpGet("plain")] public Item? Plain() => null;
                [HttpGet("awaited")] public Task<Item?> Awaited() => default!;
                [HttpGet("value-task")] public ValueTask<Item?> ValueTasked() => default;
                [HttpGet("wrapped")] public ActionResult<Item?> Wrapped() => default!;
                [HttpGet("awaited-wrapped")] public Task<ActionResult<Item?>> AwaitedWrapped() => default!;
                [HttpGet("typed")] public Ok<Item?> Typed() => default!;
                [HttpGet("union")] public Results<Ok<Item?>, NotFound> Union() => default!;
                [HttpGet("created")] public Results<Created<Item?>, NotFound<Item?>> Made() => default!;
                [HttpGet("number")] public int? Number() => null;
                [HttpGet("typed-number")] public Ok<int?> TypedNumber() => default!;
                [HttpGet("text")] public string? Text() => null;
                [HttpGet("list")] public List<Item>? List() => null;
                [HttpGet("array")] public Item[]? Array() => null;

                [HttpGet("never")] public Item Never() => default!;
                [HttpGet("never-awaited")] public Task<ActionResult<Item>> NeverAwaited() => default!;
                [HttpGet("never-typed")] public Results<Ok<Item>, NotFound> NeverTyped() => default!;
                [HttpGet("never-number")] public int NeverNumber() => 0;
                [HttpGet("never-text")] public string NeverText() => "";
                [HttpGet("never-array")] public Item?[] NeverArray() => [];

                // An annotation names a type, which cannot say that it may be null.
                [HttpGet("annotated"), ProducesResponseType<Item>(200)] public IActionResult Annotated() => default!;
                // An untyped annotation takes the declared body, nullable as it is.
                [HttpGet("untyped-annotation"), ProducesResponseType(200), ProducesResponseType(404)] public ActionResult<Item?> UntypedAnnotation() => default!;
                // Merged arms of one status: nullable when one of them is.
                [HttpGet("merged")] public Results<Ok<Item?>, Ok<Item>, NotFound> Merged() => default!;
                // A file is no value that could be null.
                [HttpGet("file")] public FileStreamResult? File() => null;
                [HttpGet("nothing")] public void Nothing() { }
            }

            #nullable disable
            [Route("o")]
            public sealed class OController : ControllerBase
            {
                [HttpGet("item")] public Item Item() => null;
                [HttpGet("text")] public ActionResult<string> Text() => null;
                [HttpGet("typed")] public Ok<Item> Typed() => null;
                [HttpGet("number")] public int Number() => 0;
            }
            #nullable restore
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
    });

    private static RestResponse Arm(string resource, string operation, int status = 200)
        => Extraction.Value.Model.Rest.Single(r => r.Name == resource).Operations.Single(o => o.Name == operation).Responses.Single(a => a.StatusCode == status);

    [Theory]
    [InlineData("Plain")]
    [InlineData("Awaited")]
    [InlineData("ValueTasked")]
    [InlineData("Wrapped")]
    [InlineData("AwaitedWrapped")]
    [InlineData("Typed")]
    [InlineData("Union")]
    [InlineData("Made", 201)]
    [InlineData("Number")]
    [InlineData("TypedNumber")]
    [InlineData("Text")]
    [InlineData("List")]
    [InlineData("Array")]
    [InlineData("UntypedAnnotation")]
    [InlineData("Merged")]
    public void A_Nullable_Return_Type_Makes_The_Body_Nullable(string operation, int status = 200)
    {
        var arm = Arm("A", operation, status);

        Assert.True(arm.IsBodyNullable, operation);
        Assert.NotEmpty(arm.BodyTypes);
    }

    [Theory]
    [InlineData("Never")]
    [InlineData("NeverAwaited")]
    [InlineData("NeverTyped")]
    [InlineData("NeverNumber")]
    [InlineData("NeverText")]
    [InlineData("NeverArray")]
    [InlineData("Annotated")]
    [InlineData("File")]
    [InlineData("Nothing")]
    public void Every_Other_Body_Is_Not_Nullable(string operation)
    {
        Assert.False(Arm("A", operation).IsBodyNullable, operation);
    }

    [Fact]
    public void The_Body_Type_Is_The_Type_Without_Its_Nullability()
    {
        Assert.Equal(new PrimitiveRef(PrimitiveKind.Int32), Arm("A", "Number").Type);
        Assert.Equal(new PrimitiveRef(PrimitiveKind.String), Arm("A", "Text").Type);
        Assert.Equal("Test.Item", Assert.IsType<NamedTypeRef>(Arm("A", "Plain").Type).Target.Value);
        // One arm for the status, with one body.
        Assert.Single(Arm("A", "Merged").BodyTypes);
    }

    [Fact]
    public void A_Reference_Type_Of_Code_Without_Nullable_Annotations_May_Be_Null()
    {
        // Nothing says that it is never null, and null is what such code returns for "none".
        Assert.True(Arm("O", "Item").IsBodyNullable);
        Assert.True(Arm("O", "Text").IsBodyNullable);
        Assert.True(Arm("O", "Typed").IsBodyNullable);
        // A value type is never null.
        Assert.False(Arm("O", "Number").IsBodyNullable);
    }
}
