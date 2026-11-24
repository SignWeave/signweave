using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #192: an action whose return type says nothing about what it writes (IActionResult,
/// ActionResult, IResult) and that declares no success response gets a 200 arm without a body.
/// The extractor does not read action bodies (ADR 0019), so it cannot know better, but it knows
/// that it does not know: SW2006 names the operation.
/// </summary>
public sealed class UnknownSuccessResponseTests
{
    [Theory]
    [InlineData("""public IActionResult Export() => File(new byte[0], "text/csv", "export.csv");""")]
    [InlineData("public ActionResult Export() => Ok(new Item(1));")]
    [InlineData("public async Task<IActionResult> Export() { await Task.Yield(); return NoContent(); }")]
    [InlineData("public IResult Export() => Results.Ok(new Item(1));")]
    [InlineData("public async ValueTask<IResult> Export() { await Task.Yield(); return Results.NoContent(); }")]
    public void An_Untyped_Result_Without_A_Success_Annotation_Warns(string action)
    {
        var warning = Assert.Single(Warnings($"[HttpGet] {action}"));

        Assert.Equal("Items.Export", warning.Subject);
        Assert.Contains("[ProducesResponseType", warning.Message);
    }

    [Fact]
    public void An_Annotation_For_An_Error_Status_Only_Still_Warns()
    {
        var warnings = Warnings("[HttpGet, ProducesResponseType(404)] public IActionResult Export() => NotFound();");

        Assert.Single(warnings);
    }

    [Theory]
    [InlineData("[HttpGet, ProducesResponseType(204)] public IActionResult Export() => NoContent();")]
    [InlineData("[HttpGet, ProducesResponseType(typeof(Item), 200)] public IActionResult Export() => Ok(new Item(1));")]
    [InlineData("[HttpGet, ProducesResponseType<Item>(201)] public IResult Export() => Results.Created();")]
    // #204: the type of [Produces] is the type of the 200 response.
    [InlineData("[HttpGet, Produces(typeof(Item))] public IActionResult Export() => Ok(new Item(1));")]
    [InlineData("[HttpGet, Produces<Item>] public IActionResult Export() => Ok(new Item(1));")]
    [InlineData("""[HttpGet, Produces("application/json", Type = typeof(Item))] public IActionResult Export() => Ok(new Item(1));""")]
    public void A_Success_Annotation_Says_What_The_Action_Writes(string action)
    {
        Assert.Empty(Warnings(action));
    }

    [Fact]
    public void A_Success_Annotation_Without_A_Type_Declares_A_Response_Without_A_Body()
    {
        // As in ApiExplorer: [ProducesResponseType(200)] says "200, nothing in it". The action
        // may write a body all the same, but then the annotation is wrong, not missing.
        var result = Extract("[HttpGet, ProducesResponseType(200)] public IActionResult Export() => Ok(new Item(1));");

        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SW2006");
        var arm = Assert.Single(Assert.Single(Assert.Single(result.Model.Rest).Operations).Responses, r => r.StatusCode == 200);
        Assert.Null(arm.Type);
    }

    [Theory]
    [InlineData("[HttpGet, Produces(typeof(Item))] public IActionResult Export() => Ok(new Item(1));", "")]
    [InlineData("[HttpGet, Produces<Item>] public IActionResult Export() => Ok(new Item(1));", "")]
    [InlineData("[HttpGet] public IActionResult Export() => Ok(new Item(1));", ", Produces(typeof(Item))")]
    public void The_Type_Of_Produces_Is_The_Body_Of_The_200_Arm(string action, string controllerAttributes)
    {
        var result = Extract(action, controllerAttributes);

        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SW2006");
        var arm = Assert.Single(Assert.Single(Assert.Single(result.Model.Rest).Operations).Responses);
        Assert.Equal(200, arm.StatusCode);
        Assert.Equal("Test.Item", Assert.IsType<SignWeave.Core.IR.NamedTypeRef>(arm.Type).Target.Value);
        Assert.Contains(result.Model.Types, t => t.Name == "Item");
    }

    [Theory]
    // A return type that says its response wins over [Produces], wherever the attribute is.
    [InlineData("[HttpGet, Produces(typeof(Other))] public ActionResult<Item> Export() => new Item(1);", "", 200, "Test.Item")]
    [InlineData("[HttpGet] public ActionResult<Item> Export() => new Item(1);", ", Produces(typeof(Other))", 200, "Test.Item")]
    [InlineData("[HttpGet] public Item Export() => new Item(1);", ", Produces(typeof(Other))", 200, "Test.Item")]
    [InlineData("[HttpGet] public void Export() { }", ", Produces(typeof(Other))", 200, null)]
    [InlineData("[HttpGet] public Task Export() => Task.CompletedTask;", ", Produces(typeof(Other))", 200, null)]
    [InlineData("[HttpGet] public Ok<Item> Export() => TypedResults.Ok(new Item(1));", ", Produces(typeof(Other))", 200, "Test.Item")]
    // [ProducesResponseType] for a success status wins, whatever the order.
    [InlineData("[HttpGet, Produces(typeof(Other)), ProducesResponseType<Item>(200)] public IActionResult Export() => Ok(new Item(1));", "", 200, "Test.Item")]
    [InlineData("[HttpGet, ProducesResponseType<Item>(201), Produces(typeof(Other))] public IActionResult Export() => Ok(new Item(1));", "", 201, "Test.Item")]
    [InlineData("[HttpGet, ProducesResponseType(204)] public IActionResult Export() => NoContent();", ", Produces(typeof(Other))", 204, null)]
    // The action's attribute wins over the controller's.
    [InlineData("[HttpGet, Produces(typeof(Item))] public IActionResult Export() => Ok(new Item(1));", ", Produces(typeof(Other))", 200, "Test.Item")]
    public void Produces_Is_The_Type_Of_An_Untyped_Result_Only(string action, string controllerAttributes, int status, string? body)
    {
        var result = Extract(action, controllerAttributes);

        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SW2006");
        var arm = Assert.Single(Assert.Single(Assert.Single(result.Model.Rest).Operations).Responses);
        Assert.Equal(status, arm.StatusCode);
        Assert.Equal(body, (arm.Type as SignWeave.Core.IR.NamedTypeRef)?.Target.Value);
    }

    [Fact]
    public void Produces_For_A_Body_That_Is_No_Json_Declares_No_Response()
    {
        Assert.Single(Warnings("""[HttpGet, Produces("text/plain", Type = typeof(string))] public IActionResult Export() => Ok("x");"""));
    }

    [Fact]
    public void Produces_With_Content_Types_Alone_Declares_No_Response()
    {
        Assert.Single(Warnings("""[HttpGet, Produces("application/json")] public IActionResult Export() => Ok(new Item(1));"""));
    }

    [Fact]
    public void A_Success_Annotation_On_The_Controller_Counts()
    {
        Assert.Empty(Warnings("[HttpGet] public IActionResult Export() => NoContent();", controllerAttributes: ", ProducesResponseType(204)"));
    }

    [Theory]
    [InlineData("public ActionResult<Item> Export() => new Item(1);")]
    [InlineData("public Results<Ok<Item>, NotFound> Export() => TypedResults.Ok(new Item(1));")]
    [InlineData("public Ok<Item> Export() => TypedResults.Ok(new Item(1));")]
    [InlineData("""public FileContentResult Export() => File(new byte[0], "text/csv");""")]
    [InlineData("public Item Export() => new Item(1);")]
    [InlineData("public void Export() { }")]
    [InlineData("public Task Export() => Task.CompletedTask;")]
    public void A_Return_Type_That_Says_What_Is_Written_Does_Not_Warn(string action)
    {
        Assert.Empty(Warnings($"[HttpGet] {action}"));
    }

    [Fact]
    public void An_Excluded_Action_Does_Not_Warn()
    {
        Assert.Empty(Warnings("[HttpGet, ClientExclude] public IActionResult Export() => NoContent();"));
    }

    private static List<SignWeave.Core.Diagnostics.SignWeaveDiagnostic> Warnings(string action, string controllerAttributes = "")
        => Extract(action, controllerAttributes).Diagnostics.Where(d => d.Code == "SW2006").ToList();

    private static ExtractionResult Extract(string action, string controllerAttributes = "")
    {
        var compilation = CompilationFixture.Build($$"""
            using System.Threading.Tasks;
            using Microsoft.AspNetCore.Http;
            using Microsoft.AspNetCore.Http.HttpResults;
            using Microsoft.AspNetCore.Mvc;
            using SignWeave;

            namespace Test;

            public sealed record Item(int Id);
            public sealed record Other(string Name);

            [ApiController, Route("items"){{controllerAttributes}}]
            public sealed class ItemsController : ControllerBase
            {
                {{action}}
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
}
