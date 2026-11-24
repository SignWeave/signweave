using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #52 / ADR 0019: [ProducesResponseType] and [ProducesErrorResponseType] describe responses
/// the return type can't (ProblemHttpResult, untyped IActionResult), with MVC ApiExplorer
/// semantics — for the same status, the attribute replaces the Results arm.
/// </summary>
public sealed class ResponseAnnotationTests
{
    private const string ProblemDetailsId = "Microsoft.AspNetCore.Mvc.ProblemDetails";

    private static ExtractionResult Extract(string controller)
    {
        var compilation = CompilationFixture.Build($$"""
            using Microsoft.AspNetCore.Http;
            using Microsoft.AspNetCore.Http.HttpResults;
            using Microsoft.AspNetCore.Mvc;
            namespace Test;
            public sealed record Dto(int X);
            public sealed record ErrorDto(string Code);
            {{controller}}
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

    private static IReadOnlyList<RestResponse> Responses(ExtractionResult result, string operation = "Get")
        => result.Model.Rest.Single().Operations.Single(o => o.Name == operation).Responses;

    private static string? Body(RestResponse response)
        => response.BodyTypes.Count == 0 ? null : Assert.IsType<NamedTypeRef>(Assert.Single(response.BodyTypes)).Target.Value;

    [Fact]
    public void Annotation_Describes_The_Status_Of_A_ProblemHttpResult_And_Silences_The_Warning()
    {
        var result = Extract("""
            [ApiController, Route("t")] public sealed class TController : ControllerBase
            {
                [HttpGet, ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
                public Results<Ok<Dto>, ProblemHttpResult> Get() => default!;
            }
            """);

        var responses = Responses(result);
        Assert.Equal([200, 404], responses.Select(r => r.StatusCode));
        Assert.Equal(ProblemDetailsId, Body(responses[1]));
        Assert.DoesNotContain(result.Warnings, w => w.Contains("ProblemHttpResult", StringComparison.Ordinal));
        Assert.Contains(result.Model.Types, t => t.Id.Value == ProblemDetailsId);
    }

    [Fact]
    public void ProblemHttpResult_Without_Annotation_Warns_And_Mentions_Both_Remedies()
    {
        var result = Extract("""
            [ApiController, Route("t")] public sealed class TController : ControllerBase
            { [HttpGet] public Results<Ok<Dto>, ProblemHttpResult> Get() => default!; }
            """);

        var warning = Assert.Single(result.Warnings, w => w.Contains("ProblemHttpResult", StringComparison.Ordinal));
        Assert.Single(result.Diagnostics, d => d.Code == "SW2001" && d.Subject == "T.Get");
        Assert.Contains("NotFound<ProblemDetails>", warning);
        Assert.Contains("[ProducesResponseType", warning);
    }

    [Theory]
    [InlineData("[ApiController, Route(\"t\")]", ProblemDetailsId)]
    [InlineData("[Route(\"t\")]", null)]
    public void Untyped_Error_Annotation_Gets_ProblemDetails_Only_Under_ApiController(string controllerAttributes, string? expectedBody)
    {
        var result = Extract($$"""
            {{controllerAttributes}} public sealed class TController : ControllerBase
            { [HttpGet, ProducesResponseType(404)] public ActionResult<Dto> Get() => default!; }
            """);

        var notFound = Assert.Single(Responses(result), r => r.StatusCode == 404);
        Assert.Equal(expectedBody, Body(notFound));
    }

    [Fact]
    public void ProducesErrorResponseType_Sets_The_Body_Of_Untyped_Error_Annotations()
    {
        var result = Extract("""
            [ApiController, Route("t"), ProducesErrorResponseType(typeof(ErrorDto))] public sealed class TController : ControllerBase
            { [HttpGet, ProducesResponseType(400)] public ActionResult<Dto> Get() => default!; }
            """);

        Assert.Equal("Test.ErrorDto", Body(Assert.Single(Responses(result), r => r.StatusCode == 400)));
        Assert.Contains(result.Model.Types, t => t.Name == "ErrorDto");
    }

    [Fact]
    public void Annotation_Replaces_A_Results_Arm_Of_The_Same_Status()
    {
        var result = Extract("""
            [ApiController, Route("t")] public sealed class TController : ControllerBase
            {
                [HttpGet, ProducesResponseType(typeof(ErrorDto), 404)]
                public Results<Ok<Dto>, NotFound> Get() => default!;
            }
            """);

        var notFound = Assert.Single(Responses(result), r => r.StatusCode == 404);
        Assert.Equal("Test.ErrorDto", Body(notFound));
        Assert.False(notFound.IsBodyOptional);
        Assert.Contains(result.Model.Types, t => t.Name == "ErrorDto");
    }

    [Fact]
    public void Untyped_Action_Result_Is_Typed_By_Its_Annotations()
    {
        var result = Extract("""
            [ApiController, Route("t")] public sealed class TController : ControllerBase
            {
                [HttpGet, ProducesResponseType(typeof(Dto), 200), ProducesResponseType(404)]
                public IActionResult Get() => default!;
            }
            """);

        var responses = Responses(result);
        Assert.Equal([200, 404], responses.Select(r => r.StatusCode));
        Assert.Equal("Test.Dto", Body(responses[0]));
        Assert.Equal(ProblemDetailsId, Body(responses[1]));
    }

    [Theory]
    [InlineData("IActionResult")]
    [InlineData("ActionResult")]
    [InlineData("IResult")]
    [InlineData("System.Threading.Tasks.Task<IResult>")]
    public void A_Success_Annotation_Replaces_The_Placeholder_Arm_Of_An_Untyped_Result(string returnType)
    {
        // #197: the 200 arm of an untyped result is a placeholder for "some success". Once an
        // annotation says which success the action answers, no arm is left that nothing declares.
        var result = Extract($$"""
            [ApiController, Route("t")] public sealed class TController : ControllerBase
            {
                [HttpPost, ProducesResponseType<Dto>(201), ProducesResponseType<ErrorDto>(422)]
                public {{returnType}} Get() => default!;
            }
            """);

        var responses = Responses(result);
        Assert.Equal([201, 422], responses.Select(r => r.StatusCode));
        Assert.Equal("Test.Dto", Body(responses[0]));
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SW2006");
    }

    [Fact]
    public void A_Success_Annotation_On_The_Controller_Replaces_The_Placeholder_Arm_Too()
    {
        var result = Extract("""
            [ApiController, Route("t"), ProducesResponseType(204)] public sealed class TController : ControllerBase
            { [HttpDelete] public IActionResult Get() => default!; }
            """);

        Assert.Equal([204], Responses(result).Select(r => r.StatusCode));
    }

    [Fact]
    public void Error_Annotations_Alone_Leave_The_Placeholder_Arm_And_Its_Warning()
    {
        // Nothing says what the action answers on success, so the client still expects 200
        // without a body, and SW2006 still says so (#192).
        var result = Extract("""
            [ApiController, Route("t")] public sealed class TController : ControllerBase
            { [HttpGet, ProducesResponseType<ErrorDto>(404)] public IActionResult Get() => default!; }
            """);

        var responses = Responses(result);
        Assert.Equal([200, 404], responses.Select(r => r.StatusCode));
        Assert.Null(Body(responses[0]));
        Assert.Single(result.Diagnostics, d => d.Code == "SW2006");
    }

    [Fact]
    public void A_Typed_Result_Keeps_Its_Success_Arm_Next_To_Another_Annotated_Success()
    {
        // Only a placeholder goes: ActionResult<T> says itself that it answers 200 with T.
        var result = Extract("""
            [ApiController, Route("t")] public sealed class TController : ControllerBase
            { [HttpPost, ProducesResponseType<Dto>(201)] public ActionResult<Dto> Get() => default!; }
            """);

        Assert.Equal([200, 201], Responses(result).Select(r => r.StatusCode));
    }

    [Fact]
    public void Untyped_Success_Annotation_Uses_The_Declared_Return_Type()
    {
        var result = Extract("""
            [ApiController, Route("t")] public sealed class TController : ControllerBase
            { [HttpGet, ProducesResponseType(200), ProducesResponseType(404)] public ActionResult<Dto> Get() => default!; }
            """);

        Assert.Equal("Test.Dto", Body(Assert.Single(Responses(result), r => r.StatusCode == 200)));
    }

    [Fact]
    public void Assembly_Level_Error_Response_Type_Is_Emitted()
    {
        var compilation = CompilationFixture.Build("""
            using Microsoft.AspNetCore.Mvc;
            [assembly: ProducesErrorResponseType(typeof(Test.ErrorDto))]
            namespace Test;
            public sealed record ErrorDto(string Code);
            [ApiController, Route("t")] public sealed class TController : ControllerBase
            { [HttpGet, ProducesResponseType(404)] public IActionResult Get() => default!; }
            """);

        var model = SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Test",
            Target = "typescript",
        }).Model;

        var notFound = Assert.Single(model.Rest.Single().Operations.Single().Responses, r => r.StatusCode == 404);
        Assert.Equal("Test.ErrorDto", Body(notFound));
        Assert.Contains(model.Types, t => t.Name == "ErrorDto");
    }

    [Fact]
    public void Untyped_Success_Annotation_Keeps_Every_Merged_Body_Of_The_Return_Type()
    {
        var result = Extract("""
            [ApiController, Route("t")] public sealed class TController : ControllerBase
            {
                [HttpGet, ProducesResponseType(200)]
                public Results<Ok<Dto>, JsonHttpResult<ErrorDto>> Get() => default!;
            }
            """);

        var ok = Assert.Single(Responses(result), r => r.StatusCode == 200);
        Assert.Equal(["Test.Dto", "Test.ErrorDto"], ok.BodyTypes.Select(t => Assert.IsType<NamedTypeRef>(t).Target.Value));
    }

    [Fact]
    public void Controller_Level_Annotations_Apply_To_Every_Action()
    {
        var result = Extract("""
            [ApiController, Route("t"), ProducesResponseType(typeof(ErrorDto), 500)] public sealed class TController : ControllerBase
            {
                [HttpGet] public ActionResult<Dto> Get() => default!;
                [HttpDelete] public NoContent Delete() => default!;
            }
            """);

        Assert.Equal([200, 500], Responses(result, "Get").Select(r => r.StatusCode));
        Assert.Equal([204, 500], Responses(result, "Delete").Select(r => r.StatusCode));
    }
}
