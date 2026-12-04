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
    // #205: a result class whose value, or whose status too, only the action's code knows.
    [InlineData("public OkObjectResult Export() => Ok(new Item(1));")]
    [InlineData("public JsonResult Export() => new(new Item(1));")]
    [InlineData("public async Task<ObjectResult> Export() { await Task.Yield(); return StatusCode(200, new Item(1)); }")]
    [InlineData("public ContentResult Export() => Content(\"text\");")]
    [InlineData("public StatusCodeResult Export() => StatusCode(202);")]
    [InlineData("public OwnResult Export() => new();")]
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

    [Theory]
    [InlineData("[HttpGet, ProducesResponseType(200)] public IActionResult Export() => Ok(new Item(1));", "", 200)]
    [InlineData("[HttpGet, ProducesResponseType(200)] public ActionResult Export() => Ok(new Item(1));", "", 200)]
    [InlineData("[HttpPost, ProducesResponseType(201)] public async Task<IActionResult> Export() { await Task.Yield(); return Created(\"/items/1\", new Item(1)); }", "", 201)]
    [InlineData("[HttpPost, ProducesResponseType(202)] public IActionResult Export() => Accepted(new Item(1));", "", 202)]
    [InlineData("[HttpGet, ProducesResponseType(200)] public IResult Export() => Results.Ok(new Item(1));", "", 200)]
    [InlineData("[HttpGet, ProducesResponseType(200)] public OkObjectResult Export() => Ok(new Item(1));", "", 200)]
    [InlineData("[HttpGet, ProducesResponseType(200)] public JsonResult Export() => new(new Item(1));", "", 200)]
    [InlineData("[HttpGet] public IActionResult Export() => Ok(new Item(1));", ", ProducesResponseType(200)", 200)]
    public void A_Success_Annotation_Without_A_Type_Keeps_The_Untyped_Body(string action, string controllerAttributes, int status)
    {
        // #321: the annotation names the status. The server still writes what the action returns,
        // which the client read without the annotation: the body stays untyped and optional.
        var result = Extract(action, controllerAttributes);

        var arm = Assert.Single(Assert.Single(Assert.Single(result.Model.Rest).Operations).Responses);
        Assert.Equal(status, arm.StatusCode);
        Assert.Equal(SignWeave.Core.IR.PrimitiveKind.Object, Assert.IsType<SignWeave.Core.IR.PrimitiveRef>(arm.Type).Kind);
        Assert.True(arm.IsBodyOptional);
        Assert.False(arm.IsBodyNullable);
        Assert.Null(arm.ContentType);
        Assert.False(arm.TakesAnySuccessStatus);
        // The body is still untyped: SW2006 says so, and how to declare it.
        var warning = Assert.Single(result.Diagnostics, d => d.Code == "SW2006");
        Assert.Contains($"declares the status {status} without a type", warning.Message);
        Assert.Contains("untyped", warning.Message);
        Assert.Contains($"[ProducesResponseType<T>({status})]", warning.Message);
    }

    [Fact]
    public void Several_Success_Annotations_Without_A_Type_Each_Keep_The_Untyped_Body()
    {
        var result = Extract("[HttpPost, ProducesResponseType(202), ProducesResponseType(200), ProducesResponseType(204), ProducesResponseType(404)] public IActionResult Export() => Ok(new Item(1));");

        var responses = Assert.Single(Assert.Single(result.Model.Rest).Operations).Responses;
        Assert.Equal([200, 202, 204, 404], responses.Select(r => r.StatusCode).Order());
        foreach (var arm in responses.Where(r => r.StatusCode is 200 or 202))
        {
            Assert.Equal(SignWeave.Core.IR.PrimitiveKind.Object, Assert.IsType<SignWeave.Core.IR.PrimitiveRef>(arm.Type).Kind);
            Assert.True(arm.IsBodyOptional);
        }
        // 204 never has a body; an error status has the default error body.
        Assert.Empty(responses.Single(r => r.StatusCode == 204).BodyTypes);
        Assert.Equal("Microsoft.AspNetCore.Mvc.ProblemDetails", Assert.IsType<SignWeave.Core.IR.NamedTypeRef>(responses.Single(r => r.StatusCode == 404).Type).Target.Value);
        // One warning, for every status whose body is untyped.
        var warning = Assert.Single(result.Diagnostics, d => d.Code == "SW2006");
        Assert.Contains("declares the statuses 200 and 202 without a type", warning.Message);
    }

    [Theory]
    // Another annotation of the status says what its body is.
    [InlineData("[HttpGet, ProducesResponseType(200), ProducesResponseType<Item>(200)] public IActionResult Export() => Ok(new Item(1));", "Test.Item")]
    [InlineData("[HttpGet, ProducesResponseType(200), ProducesResponseType(typeof(void), 200)] public IActionResult Export() => Ok(new Item(1));", null)]
    // A status code alone never writes a body.
    [InlineData("[HttpGet, ProducesResponseType(200)] public StatusCodeResult Export() => StatusCode(200);", null)]
    public void An_Untyped_Annotation_Has_No_Untyped_Body_Where_Something_Says_What_Is_Written(string action, string? body)
    {
        var result = Extract(action);

        var arm = Assert.Single(Assert.Single(Assert.Single(result.Model.Rest).Operations).Responses);
        Assert.Equal(200, arm.StatusCode);
        Assert.DoesNotContain(arm.BodyTypes, t => t is SignWeave.Core.IR.PrimitiveRef { Kind: SignWeave.Core.IR.PrimitiveKind.Object });
        Assert.Equal(body, (arm.Type as SignWeave.Core.IR.NamedTypeRef)?.Target.Value);
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SW2006");
    }

    [Fact]
    public void Only_The_Untyped_Statuses_Are_Named()
    {
        var result = Extract("[HttpGet, ProducesResponseType(200), ProducesResponseType<Item>(202)] public IActionResult Export() => Ok(new Item(1));");

        var responses = Assert.Single(Assert.Single(result.Model.Rest).Operations).Responses;
        Assert.IsType<SignWeave.Core.IR.PrimitiveRef>(responses.Single(r => r.StatusCode == 200).Type);
        Assert.Equal("Test.Item", Assert.IsType<SignWeave.Core.IR.NamedTypeRef>(responses.Single(r => r.StatusCode == 202).Type).Target.Value);
        var warning = Assert.Single(result.Diagnostics, d => d.Code == "SW2006");
        Assert.Contains("declares the status 200 without a type", warning.Message);
    }

    [Theory]
    // [ProducesResponseType] for a success status wins over [Produces]: the body stays untyped.
    [InlineData("[HttpGet, Produces(typeof(Item)), ProducesResponseType(200)] public IActionResult Export() => Ok(new Item(1));", "SW2006")]
    // A return type whose status is only known at run time: the placeholder's body too, SW2001 as before.
    [InlineData("[HttpGet, ProducesResponseType(200)] public JsonHttpResult<Item> Export() => TypedResults.Json(new Item(1));", "SW2001")]
    public void Every_Placeholder_Keeps_Its_Untyped_Body_Under_An_Untyped_Annotation(string action, string warning)
    {
        var result = Extract(action);

        var arm = Assert.Single(Assert.Single(Assert.Single(result.Model.Rest).Operations).Responses);
        Assert.Equal(200, arm.StatusCode);
        Assert.Equal(SignWeave.Core.IR.PrimitiveKind.Object, Assert.IsType<SignWeave.Core.IR.PrimitiveRef>(arm.Type).Kind);
        Assert.True(arm.IsBodyOptional);
        Assert.Contains(result.Diagnostics, d => d.Code == warning);
        // SW2006 only where the return type is an untyped result: SW2001 already names a JsonHttpResult<T>.
        Assert.Equal(warning == "SW2006", result.Diagnostics.Any(d => d.Code == "SW2006"));
    }

    [Fact]
    public void A_Repeated_Annotation_Names_Its_Status_Once()
    {
        var result = Extract("[HttpGet, ProducesResponseType(200), ProducesResponseType(200)] public IActionResult Export() => Ok(new Item(1));");

        var arm = Assert.Single(Assert.Single(Assert.Single(result.Model.Rest).Operations).Responses);
        Assert.Equal(SignWeave.Core.IR.PrimitiveKind.Object, Assert.IsType<SignWeave.Core.IR.PrimitiveRef>(arm.Type).Kind);
        var warning = Assert.Single(result.Diagnostics, d => d.Code == "SW2006");
        Assert.Contains("declares the status 200 without a type", warning.Message);
    }

    [Fact]
    public void Without_An_Annotation_The_Warning_Asks_For_A_Typed_One_Or_For_None()
    {
        // An annotation without a type would keep the body untyped (#321): the remedy names the
        // type, or that there is no body.
        var warning = Assert.Single(Warnings("[HttpGet] public IActionResult Export() => Ok(new Item(1));"));

        Assert.Contains("[ProducesResponseType<T>(200)] for a body", warning.Message);
        Assert.EndsWith("[ProducesResponseType(204)] or [ProducesResponseType(typeof(void), 200)] where the action writes none.", warning.Message);
        // A status code alone writes no body: an annotation without a type says all there is.
        Assert.EndsWith("[ProducesResponseType].", Assert.Single(Warnings("[HttpGet] public StatusCodeResult Export() => StatusCode(202);")).Message);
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
    // #205: a result class with a fixed status that writes nothing.
    [InlineData("public NoContentResult Export() => NoContent();")]
    [InlineData("public OkResult Export() => Ok();")]
    [InlineData("public EmptyResult Export() => new();")]
    [InlineData("public NotFoundResult Export() => NotFound();")]
    [InlineData("public Task Export() => Task.CompletedTask;")]
    public void A_Return_Type_That_Says_What_Is_Written_Does_Not_Warn(string action)
    {
        Assert.Empty(Warnings($"[HttpGet] {action}"));
    }

    [Theory]
    [InlineData("public NoContentResult Export() => NoContent();", 204, null)]
    [InlineData("public OkResult Export() => Ok();", 200, null)]
    [InlineData("public EmptyResult Export() => new();", 200, null)]
    [InlineData("public async Task<NoContentResult> Export() { await Task.Yield(); return NoContent(); }", 204, null)]
    // Under [ApiController] the framework writes a ProblemDetails into an empty error result.
    [InlineData("public NotFoundResult Export() => NotFound();", 404, "Microsoft.AspNetCore.Mvc.ProblemDetails")]
    [InlineData("public UnprocessableEntityResult Export() => UnprocessableEntity();", 422, "Microsoft.AspNetCore.Mvc.ProblemDetails")]
    // A value only the action knows: the status of the class, with a body of a type only that
    // code knows (#241, #267), on a success status as on an error status.
    [InlineData("public OkObjectResult Export() => Ok(new Item(1));", 200, "unknown")]
    [InlineData("public CreatedAtActionResult Export() => CreatedAtAction(\"Export\", new Item(1));", 201, "unknown")]
    [InlineData("public AcceptedResult Export() => Accepted(new Item(1));", 202, "unknown")]
    [InlineData("public ConflictObjectResult Export() => Conflict(new Item(1));", 409, "unknown")]
    [InlineData("public BadRequestObjectResult Export() => BadRequest(\"x\");", 400, "unknown")]
    // A status only the action knows: the placeholder, whose body is unknown as well (#267).
    [InlineData("public JsonResult Export() => new(new Item(1));", 200, "unknown")]
    [InlineData("public ObjectResult Export() => StatusCode(200, new Item(1));", 200, "unknown")]
    [InlineData("public OwnResult Export() => new();", 200, "unknown")]
    // A status only the action knows, and never a body (#267): no body, as before.
    [InlineData("public StatusCodeResult Export() => StatusCode(202);", 200, null)]
    public void A_Result_Class_Is_Its_Status_And_Never_A_Body_Of_Its_Own_Type(string action, int status, string? body)
    {
        var result = Extract($"[HttpGet] {action}");

        var arm = Assert.Single(Assert.Single(Assert.Single(result.Model.Rest).Operations).Responses);
        Assert.Equal(status, arm.StatusCode);
        // "unknown": an error status with a value, whose type only the action's code knows (#241).
        Assert.Equal(body, arm.Type is SignWeave.Core.IR.PrimitiveRef { Kind: SignWeave.Core.IR.PrimitiveKind.Object } ? "unknown" : (arm.Type as SignWeave.Core.IR.NamedTypeRef)?.Target.Value);
        Assert.Equal(body is not null, arm.IsBodyOptional);
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SW4002");
    }

    [Theory]
    [InlineData("public IActionResult Export() => Ok(new Item(1));")]
    [InlineData("public ActionResult Export() => Ok(new Item(1));")]
    [InlineData("public async Task<IActionResult> Export() { await Task.Yield(); return Ok(new Item(1)); }")]
    [InlineData("public IResult Export() => Results.Ok(new Item(1));")]
    // A status declared for errors only leaves the placeholder, and its body.
    [InlineData("[ProducesResponseType(404)] public IActionResult Export() => Ok(new Item(1));")]
    public void The_Placeholder_Has_A_Body_Of_A_Type_Nobody_Declares(string action)
    {
        // #267: the action writes something on success; the client hands it out untyped.
        var result = Extract($"[HttpGet] {action}");

        var arm = Assert.Single(Assert.Single(Assert.Single(result.Model.Rest).Operations).Responses, r => r.StatusCode == 200);
        Assert.Equal(SignWeave.Core.IR.PrimitiveKind.Object, Assert.IsType<SignWeave.Core.IR.PrimitiveRef>(arm.Type).Kind);
        Assert.True(arm.IsBodyOptional);
        Assert.Null(arm.ContentType);
        var warning = Assert.Single(result.Diagnostics, d => d.Code == "SW2006");
        Assert.Contains("untyped", warning.Message);
        Assert.DoesNotContain("without a body", warning.Message);
    }

    [Theory]
    [InlineData("[HttpGet, ProducesResponseType(typeof(void), 200)] public IActionResult Export() => Ok(new Item(1));", 200)]
    [InlineData("[HttpGet, ProducesResponseType(204)] public OkObjectResult Export() => Ok(new Item(1));", 204)]
    public void A_Success_Status_Declared_With_Void_Or_204_Has_No_Body(string action, int status)
    {
        var result = Extract(action);

        var arm = Assert.Single(Assert.Single(Assert.Single(result.Model.Rest).Operations).Responses);
        Assert.Equal(status, arm.StatusCode);
        Assert.Empty(arm.BodyTypes);
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SW2006");
    }

    [Fact]
    public void Produces_Gives_The_Placeholder_A_Body_That_Has_To_Be_There()
    {
        var result = Extract("[HttpGet, Produces(typeof(Item))] public IActionResult Export() => Ok(new Item(1));");

        var arm = Assert.Single(Assert.Single(Assert.Single(result.Model.Rest).Operations).Responses);
        Assert.IsType<SignWeave.Core.IR.NamedTypeRef>(arm.Type);
        Assert.False(arm.IsBodyOptional);
    }

    [Theory]
    [InlineData("[HttpGet, ProducesResponseType<Item>(200)] public OkObjectResult Export() => Ok(new Item(1));", 200)]
    [InlineData("[HttpGet, ProducesResponseType<Item>(201)] public CreatedResult Export() => Created(\"/items/1\", new Item(1));", 201)]
    [InlineData("[HttpGet, Produces(typeof(Item))] public JsonResult Export() => new(new Item(1));", 200)]
    // A success annotation for another status replaces the placeholder, whatever its status.
    [InlineData("[HttpGet, ProducesResponseType<Item>(200)] public CreatedResult Export() => Created(\"/items/1\", new Item(1));", 200)]
    public void An_Annotation_Says_What_A_Result_Class_Writes(string action, int status)
    {
        var result = Extract(action);

        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SW2006");
        var arm = Assert.Single(Assert.Single(Assert.Single(result.Model.Rest).Operations).Responses);
        Assert.Equal(status, arm.StatusCode);
        Assert.Equal("Test.Item", Assert.IsType<SignWeave.Core.IR.NamedTypeRef>(arm.Type).Target.Value);
    }

    [Fact]
    public void A_Result_Class_With_An_Error_Status_And_A_Value_Warns_Until_Its_Status_Is_Annotated()
    {
        var warning = Assert.Single(Warnings("[HttpGet] public NotFoundObjectResult Export() => NotFound(new Item(1));"));
        Assert.Contains("status 404", warning.Message);

        Assert.Empty(Warnings("[HttpGet, ProducesResponseType<Item>(404)] public NotFoundObjectResult Export() => NotFound(new Item(1));"));
    }

    [Fact]
    public void Without_ApiController_An_Empty_Error_Result_Has_No_Body()
    {
        var result = Extract("[HttpGet] public NotFoundResult Export() => NotFound();", apiController: false);

        var arm = Assert.Single(Assert.Single(Assert.Single(result.Model.Rest).Operations).Responses);
        Assert.Equal(404, arm.StatusCode);
        Assert.Null(arm.Type);
    }

    [Fact]
    public void An_Excluded_Action_Does_Not_Warn()
    {
        Assert.Empty(Warnings("[HttpGet, ClientExclude] public IActionResult Export() => NoContent();"));
    }

    private static List<SignWeave.Core.Diagnostics.SignWeaveDiagnostic> Warnings(string action, string controllerAttributes = "")
        => Extract(action, controllerAttributes).Diagnostics.Where(d => d.Code == "SW2006").ToList();

    private static ExtractionResult Extract(string action, string controllerAttributes = "", bool apiController = true)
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

            public sealed class OwnResult : IActionResult
            {
                public Task ExecuteResultAsync(ActionContext context) => Task.CompletedTask;
            }

            [{{(apiController ? "ApiController, " : "")}}Route("items"){{controllerAttributes}}]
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
