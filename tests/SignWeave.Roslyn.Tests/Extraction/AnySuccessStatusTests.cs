using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// ADR 0040, section 7: the success arm of an action that says nothing about its success status
/// takes every 2xx (<see cref="RestResponse.TakesAnySuccessStatus"/>). A return type, an
/// annotation or a result class that says the status keeps that one status.
/// </summary>
public sealed class AnySuccessStatusTests
{
    [Theory]
    [InlineData("public IActionResult Get() => Ok(new Item(1));")]
    [InlineData("public ActionResult Get() => Ok(new Item(1));")]
    [InlineData("public IResult Get() => Results.Ok(new Item(1));")]
    [InlineData("public ObjectResult Get() => StatusCode(200, new Item(1));")]
    [InlineData("public StatusCodeResult Get() => StatusCode(204);")]
    [InlineData("public Task<IActionResult> Get() => Task.FromResult<IActionResult>(Ok());")]
    public void Nothing_Says_The_Status_So_The_Arm_Takes_Every_2xx(string action)
    {
        var arm = Assert.Single(Responses(action));

        Assert.Equal(200, arm.StatusCode);
        Assert.True(arm.TakesAnySuccessStatus);
    }

    [Theory]
    [InlineData("public CreatedResult Get() => Created(\"/items/1\", new Item(1));", 201)]
    [InlineData("public OkObjectResult Get() => Ok(new Item(1));", 200)]
    [InlineData("public AcceptedResult Get() => Accepted(new Item(1));", 202)]
    [InlineData("public NoContentResult Get() => NoContent();", 204)]
    [InlineData("public ActionResult<Item> Get() => new Item(1);", 200)]
    [InlineData("public Created<Item> Get() => TypedResults.Created(\"/items/1\", new Item(1));", 201)]
    public void A_Type_That_Says_The_Status_Keeps_It(string action, int status)
    {
        var arm = Assert.Single(Responses(action));

        Assert.Equal(status, arm.StatusCode);
        Assert.False(arm.TakesAnySuccessStatus);
    }

    [Theory]
    [InlineData("[ProducesResponseType<Item>(200)] public IActionResult Get() => Ok(new Item(1));", 200)]
    [InlineData("[ProducesResponseType(204)] public IActionResult Get() => NoContent();", 204)]
    [InlineData("[Produces(typeof(Item))] public IActionResult Get() => Ok(new Item(1));", 200)]
    public void An_Annotation_Of_The_Success_Keeps_Its_Status(string action, int status)
    {
        var arm = Assert.Single(Responses(action));

        Assert.Equal(status, arm.StatusCode);
        Assert.False(arm.TakesAnySuccessStatus);
    }

    [Fact]
    public void A_Declared_Error_Status_Keeps_Its_Own_Arm()
    {
        var arms = Responses("[ProducesResponseType(404)] public IActionResult Get() => NotFound();");

        Assert.Collection(
            arms.OrderBy(a => a.StatusCode),
            success => Assert.True(success is { StatusCode: 200, TakesAnySuccessStatus: true }),
            missing => Assert.True(missing is { StatusCode: 404, TakesAnySuccessStatus: false }));
    }

    private static IReadOnlyList<RestResponse> Responses(string action)
    {
        var compilation = CompilationFixture.Build($$"""
            using System.Threading.Tasks;
            using Microsoft.AspNetCore.Http;
            using Microsoft.AspNetCore.Http.HttpResults;
            using Microsoft.AspNetCore.Mvc;

            namespace Test;

            public sealed record Item(int Id);

            [Route("items")]
            public sealed class ItemsController : ControllerBase
            {
                [HttpGet] {{action}}
            }
            """);
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));

        var result = SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Test",
            Target = "typescript",
        });
        return Assert.Single(Assert.Single(result.Model.Rest).Operations).Responses;
    }
}
