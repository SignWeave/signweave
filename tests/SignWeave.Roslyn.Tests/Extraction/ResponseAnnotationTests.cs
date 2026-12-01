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
    public void Annotation_Joins_A_Results_Arm_Of_The_Same_Status()
    {
        // #273: the server answers with what the action returns as well, here a 404 without a
        // body, so the annotation's body is optional.
        var result = Extract("""
            [ApiController, Route("t")] public sealed class TController : ControllerBase
            {
                [HttpGet, ProducesResponseType(typeof(ErrorDto), 404)]
                public Results<Ok<Dto>, NotFound> Get() => default!;
            }
            """);

        var notFound = Assert.Single(Responses(result), r => r.StatusCode == 404);
        Assert.Equal("Test.ErrorDto", Body(notFound));
        Assert.True(notFound.IsBodyOptional);
        Assert.Contains(result.Model.Types, t => t.Name == "ErrorDto");
    }

    [Fact]
    public void Annotation_Keeps_The_Body_Of_A_Results_Arm_Of_The_Same_Status()
    {
        // #273: BadRequest<ErrorDto> is what the action writes; the annotation adds a text.
        var result = Extract("""
            [ApiController, Route("t")] public sealed class TController : ControllerBase
            {
                [HttpGet, ProducesResponseType(typeof(string), 400), ProducesResponseType(typeof(Dto), 200)]
                public Results<Ok<Dto>, BadRequest<ErrorDto>> Get() => default!;
            }
            """);

        var badRequest = Assert.Single(Responses(result), r => r.StatusCode == 400);
        Assert.Equal(["Test.ErrorDto", "string"], badRequest.BodyTypes.Select(BodyName));
        Assert.False(badRequest.IsBodyOptional);
        Assert.Equal(["Test.Dto"], Assert.Single(Responses(result), r => r.StatusCode == 200).BodyTypes.Select(BodyName));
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
        // Nothing says what the action answers on success, so the client still expects 200,
        // with a body of a type nobody declares (#267), and SW2006 still says so (#192).
        var result = Extract("""
            [ApiController, Route("t")] public sealed class TController : ControllerBase
            { [HttpGet, ProducesResponseType<ErrorDto>(404)] public IActionResult Get() => default!; }
            """);

        var responses = Responses(result);
        Assert.Equal([200, 404], responses.Select(r => r.StatusCode));
        Assert.Equal(PrimitiveKind.Object, Assert.IsType<PrimitiveRef>(responses[0].Type).Kind);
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
                public Results<Ok<Dto>, Ok<ErrorDto>> Get() => default!;
            }
            """);

        var ok = Assert.Single(Responses(result), r => r.StatusCode == 200);
        Assert.Equal(["Test.Dto", "Test.ErrorDto"], ok.BodyTypes.Select(t => Assert.IsType<NamedTypeRef>(t).Target.Value));
    }

    [Fact]
    public void A_JsonHttpResult_Belongs_To_The_Status_An_Annotation_Names_Its_Type_For()
    {
        // #196: TypedResults.Json(value, statusCode: 401) has a status only known at run time.
        // It was read as 200, which typed the 200 arm Dto | ErrorDto (SW2004).
        var result = Extract("""
            [ApiController, Route("t")] public sealed class TController : ControllerBase
            {
                [HttpPost, ProducesResponseType<ErrorDto>(401)]
                public Results<Ok<Dto>, JsonHttpResult<ErrorDto>> Get() => default!;
            }
            """);

        var responses = Responses(result);
        Assert.Equal([200, 401], responses.Select(r => r.StatusCode));
        Assert.Equal("Test.Dto", Body(responses[0]));
        Assert.Equal("Test.ErrorDto", Body(responses[1]));
        Assert.DoesNotContain(result.Diagnostics, d => d.Code is "SW2001" or "SW2004");
    }

    [Theory]
    [InlineData("")]
    [InlineData(", ProducesResponseType<ProblemDetails>(401)")] // another type: says nothing about ErrorDto
    [InlineData(", ProducesResponseType(200)")]                 // untyped: the declared success body, which is Dto
    public void A_JsonHttpResult_No_Annotation_Names_Is_Not_Part_Of_The_Result_And_Warns(string annotation)
    {
        var result = Extract($$"""
            [ApiController, Route("t")] public sealed class TController : ControllerBase
            {
                [HttpPost{{annotation}}]
                public Results<Ok<Dto>, JsonHttpResult<ErrorDto>> Get() => default!;
            }
            """);

        Assert.DoesNotContain(Responses(result), r => r.BodyTypes.Any(t => t is NamedTypeRef { Target.Value: "Test.ErrorDto" }));
        Assert.Equal("Test.Dto", Body(Assert.Single(Responses(result), r => r.StatusCode == 200)));
        var warning = Assert.Single(result.Diagnostics, d => d.Code == "SW2001");
        Assert.Equal("T.Get", warning.Subject);
        Assert.Contains("JsonHttpResult<ErrorDto>", warning.Message);
        Assert.Contains("[ProducesResponseType<ErrorDto>", warning.Message);
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SW2004");
    }

    [Fact]
    public void A_JsonHttpResult_Named_For_Two_Statuses_Belongs_To_Both()
    {
        var result = Extract("""
            [ApiController, Route("t")] public sealed class TController : ControllerBase
            {
                [HttpPost, ProducesResponseType<ErrorDto>(401), ProducesResponseType<ErrorDto>(423)]
                public Results<NoContent, JsonHttpResult<ErrorDto>> Get() => default!;
            }
            """);

        Assert.Equal([204, 401, 423], Responses(result).Select(r => r.StatusCode));
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SW2001");
    }

    [Fact]
    public void A_Result_Of_Runtime_Statuses_Only_Has_The_Placeholder_Arm_Until_A_Success_Is_Annotated()
    {
        // Like an untyped result (#197): the type names no status, so 200 with a body nobody
        // declares stands in for "some success" until an annotation says which.
        var bare = Extract("""
            [ApiController, Route("t")] public sealed class TController : ControllerBase
            { [HttpGet] public JsonHttpResult<Dto> Get() => default!; }
            """);
        var only = Assert.Single(Responses(bare));
        Assert.Equal(200, only.StatusCode);
        Assert.Equal(PrimitiveKind.Object, Assert.IsType<PrimitiveRef>(only.Type).Kind);
        Assert.Single(bare.Diagnostics, d => d.Code == "SW2001");

        var annotated = Extract("""
            [ApiController, Route("t")] public sealed class TController : ControllerBase
            { [HttpGet, ProducesResponseType<Dto>(201), ProducesResponseType<ErrorDto>(409)] public Results<JsonHttpResult<Dto>, JsonHttpResult<ErrorDto>> Get() => default!; }
            """);
        Assert.Equal([201, 409], Responses(annotated).Select(r => r.StatusCode));
        Assert.DoesNotContain(annotated.Diagnostics, d => d.Code is "SW2001" or "SW2006");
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

    /// <summary>
    /// #273: two annotations for one status declare two bodies of that status, and the arm keeps
    /// both, for an error status and for a success status, in the order of the attributes. How a
    /// client tells them apart is the arm's business (ADR 0038).
    /// </summary>
    [Theory]
    [InlineData("ErrorDto", "string", 400, "Test.ErrorDto", "string")]
    [InlineData("string", "ErrorDto", 400, "string", "Test.ErrorDto")]
    [InlineData("Dto", "ErrorDto", 200, "Test.Dto", "Test.ErrorDto")]
    public void Two_Annotations_For_One_Status_Keep_Both_Bodies(string first, string second, int status, string firstBody, string secondBody)
    {
        var result = Extract($$"""
            [ApiController, Route("t")] public sealed class TController : ControllerBase
            {
                [HttpGet, ProducesResponseType(typeof(Dto), 200), ProducesResponseType(typeof({{first}}), {{status}}), ProducesResponseType(typeof({{second}}), {{status}})]
                public IActionResult Get() => default!;
            }
            """);

        var arm = Assert.Single(Responses(result), r => r.StatusCode == status);
        Assert.Equal([firstBody, secondBody], arm.BodyTypes.Select(BodyName));
    }

    private static string BodyName(TypeRef type) => type switch
    {
        NamedTypeRef named => named.Target.Value,
        PrimitiveRef primitive => primitive.Kind.ToString().ToLowerInvariant(),
        _ => type.ToString(),
    };
}
