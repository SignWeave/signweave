using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #351: an action under <c>[ApiController]</c> whose own return statements answer
/// <c>BadRequest()</c> of MVC (an <c>IActionResult</c>, an <c>ActionResult&lt;T&gt;</c>) has
/// that answer written by MVC's client error mapping as a <c>ProblemDetails</c> without
/// <c>errors</c>, in every set-up (<c>MvcBadRequestErrorsTests</c> of the .NET adapter measures
/// it); so does <c>Problem(statusCode: 400)</c>. It arrives in the arm that model validation
/// types as <c>ValidationProblemDetails</c> (or an annotation types as one of the framework's
/// validation problems), so
/// the member is optional, declared once on <c>HttpValidationProblemDetails</c>, as for #345; the
/// arm stays as it is, and nothing warns.
/// </summary>
public sealed class MvcBadRequestErrorsTests
{
    private static ExtractionResult Extract(string setup, string actions, string attribute = "[ApiController]")
    {
        var compilation = CompilationFixture.Build($$"""
            using System.Threading.Tasks;
            using Microsoft.AspNetCore.Builder;
            using Microsoft.AspNetCore.Http;
            using Microsoft.AspNetCore.Http.HttpResults;
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.Extensions.DependencyInjection;

            namespace Lanterns;

            public sealed record Lantern(int Id, string Title);

            public sealed record Denial(string Reason);

            public static class Startup
            {
                public static void Configure(IServiceCollection services, WebApplication app)
                {
                    services.AddControllers();
                    {{setup}}
                }
            }

            {{attribute}}
            [Route("lanterns")]
            public sealed class LanternsController : ControllerBase
            {
                {{actions}}
            }
            """);
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));

        return SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Lanterns",
            Target = "typescript",
        });
    }

    /// <summary>The <c>errors</c> member of a well-known type, its own or its base's; null where the type is not in the model.</summary>
    private static string? Errors(ExtractionResult result, string name)
    {
        var record = result.Model.Types.OfType<RecordType>().SingleOrDefault(t => t.Name == name);
        if (record is null)
            return null;
        var field = record.Fields.SingleOrDefault(f => f.WireName == "errors");
        while (field is null && record.BaseType is { } baseId)
        {
            record = result.Model.Types.OfType<RecordType>().Single(t => t.Id == baseId);
            field = record.Fields.SingleOrDefault(f => f.WireName == "errors");
        }
        Assert.NotNull(field);
        return string.Join(" ", new[]
        {
            field.IsRequired ? "required" : "",
            field.MayBeOmittedByServer ? "optional" : "",
            field.IsNullable ? "nullable" : "",
        }.Where(s => s.Length > 0));
    }

    private static string BaseOf(ExtractionResult result, string name)
        => result.Model.Types.OfType<RecordType>().Single(t => t.Name == name).BaseType!.Value.Value.Split('.')[^1];

    /// <summary>The arm of a status as <c>Body|Body?</c>; null where the status has no arm.</summary>
    private static string? Arm(ExtractionResult result, string operation, int status)
        => result.Model.Rest.Single().Operations.Single(o => o.Name == operation).Responses.SingleOrDefault(r => r.StatusCode == status) is not { } arm
            ? null
            : arm.BodyTypes.Count == 0
                ? ""
                : string.Join("|", arm.BodyTypes.Select(t => t is NamedTypeRef named ? named.Target.Value.Split('.')[^1] : "object")) + (arm.IsBodyOptional ? "?" : "");

    public static TheoryData<string, string> EmptyBadRequests => new()
    {
        { "", "public ActionResult<Lantern> Add(Lantern lantern) => BadRequest();" },
        { "", "public IActionResult Add(Lantern lantern) => BadRequest();" },
        { "", "public ActionResult Add(Lantern lantern) => BadRequest();" },
        { "", "public ActionResult<Lantern> Add(Lantern lantern) => lantern.Title == \"taken\" ? BadRequest() : lantern;" },
        { "", "public async Task<IActionResult> Add(Lantern lantern) { await Task.Yield(); if (lantern.Title == \"taken\") return BadRequest(); return Ok(lantern); }" },
        { "", "public ActionResult<Lantern> Add(Lantern lantern) { switch (lantern.Id) { case 0: return StatusCode(400); default: return lantern; } }" },
        { "", "public ActionResult<Lantern> Add(Lantern lantern) => new BadRequestResult();" },
        { "", "public IActionResult Add(Lantern lantern) => new StatusCodeResult(400);" },
        { "", "public IActionResult Add(Lantern lantern) => lantern.Id switch { 0 => NotFound(), 1 => (IActionResult)BadRequest(), _ => Ok() };" },
        // The client error mapping writes it in every set-up (measured).
        { "services.AddProblemDetails();", "public ActionResult<Lantern> Add(Lantern lantern) => BadRequest();" },
        { "app.UseStatusCodePages();", "public ActionResult<Lantern> Add(Lantern lantern) => BadRequest();" },
        { "services.AddProblemDetails(); app.UseStatusCodePages();", "public IActionResult Add(Lantern lantern) => BadRequest();" },
        // Turned off, the answer is empty or filled by the pages: the arm reads both (not read).
        { "services.Configure<ApiBehaviorOptions>(o => o.SuppressMapClientErrors = true);", "public ActionResult<Lantern> Add(Lantern lantern) => BadRequest();" },
        // A mapping of the backend's own changes the title and the type, never errors.
        { "services.Configure<ApiBehaviorOptions>(o => o.ClientErrorMapping[400].Title = \"Refused\");", "public ActionResult<Lantern> Add(Lantern lantern) => BadRequest();" },
        // Problem(…) with the constant status 400 writes a problem without errors, in every set-up.
        { "", "public ActionResult<Lantern> Add(Lantern lantern) => Problem(statusCode: 400, title: \"Taken\");" },
        { "", "public IActionResult Add(Lantern lantern) => Problem(detail: \"taken\", statusCode: StatusCodes.Status400BadRequest);" },
        { "", "public IActionResult Add(Lantern lantern) => Problem(\"taken\", null, 400);" },
        { "services.Configure<ApiBehaviorOptions>(o => o.SuppressMapClientErrors = true);", "public IActionResult Add(Lantern lantern) => Problem(statusCode: 400);" },
    };

    public static TheoryData<string, string, string> ValidationProblemAnnotations => new()
    {
        // The framework's validation problem as the arm's only body, however it is declared:
        // the problem without errors arrives in it, as in the derived arm.
        { "[ApiController]", "[HttpPost(\"add\"), ProducesResponseType<ValidationProblemDetails>(400)] public ActionResult<Lantern> Add(Lantern lantern) => BadRequest();", "ValidationProblemDetails" },
        { "[ApiController]", "[HttpPost(\"add\"), ProducesResponseType(typeof(HttpValidationProblemDetails), 400)] public ActionResult<Lantern> Add(Lantern lantern) => BadRequest();", "HttpValidationProblemDetails" },
        { "[ApiController]", "[HttpPost(\"add\"), ProducesResponseType<ValidationProblemDetails>(400)] public IActionResult Add(Lantern lantern) => Problem(statusCode: 400);", "ValidationProblemDetails" },
        { "[ApiController, ProducesResponseType<ValidationProblemDetails>(400)]", "[HttpPost(\"add\")] public ActionResult<Lantern> Add(Lantern lantern) => BadRequest();", "ValidationProblemDetails" },
        // DefaultApiConventions declares 400 with the default error body, the validation problem here.
        { "[ApiController]", "[HttpPost(\"add\"), ApiConventionMethod(typeof(DefaultApiConventions), nameof(DefaultApiConventions.Post))] public ActionResult<Lantern> Add(Lantern lantern) => BadRequest();", "ValidationProblemDetails" },
    };

    [Theory]
    [MemberData(nameof(ValidationProblemAnnotations))]
    public void An_Arm_Of_The_Framework_Validation_Problem_From_An_Annotation_Or_A_Convention_Has_It_Optional_As_Well(string attribute, string action, string arm)
    {
        var result = Extract("", action, attribute);

        Assert.Equal(arm, Arm(result, "Add", 400));
        Assert.Equal("optional", Errors(result, arm));
        if (arm == "ValidationProblemDetails")
            Assert.Equal("HttpValidationProblemDetails", BaseOf(result, arm));
        Assert.DoesNotContain(result.Diagnostics, d => d.Code is "SW2004" or "SW2029");
    }

    [Theory]
    [MemberData(nameof(EmptyBadRequests))]
    public void A_BadRequest_Of_Mvc_In_The_Actions_Code_Makes_The_Errors_Of_The_Validation_Problem_Optional(string setup, string action)
    {
        var result = Extract(setup, "[HttpPost(\"add\")] " + action);

        Assert.Equal("ValidationProblemDetails", Arm(result, "Add", 400));
        Assert.Equal("optional", Errors(result, "ValidationProblemDetails"));
        Assert.Equal("HttpValidationProblemDetails", BaseOf(result, "ValidationProblemDetails"));
        Assert.Empty(result.Model.Types.OfType<RecordType>().Single(t => t.Name == "ValidationProblemDetails").Fields);
        Assert.DoesNotContain(result.Diagnostics, d => d.Code is "SW2004" or "SW2029");
    }

    [Theory]
    // A value: written as it is.
    [InlineData("public ActionResult<Lantern> Add(Lantern lantern) => BadRequest(new Denial(\"taken\"));")]
    [InlineData("public ActionResult<Lantern> Add(Lantern lantern) => BadRequest(ModelState);")]
    [InlineData("public IActionResult Add(Lantern lantern) => StatusCode(400, new Denial(\"taken\"));")]
    [InlineData("public IActionResult Add(Lantern lantern) => ValidationProblem(ModelState);")]
    // Another status.
    [InlineData("public IActionResult Add(Lantern lantern) => NotFound();")]
    [InlineData("public IActionResult Add(Lantern lantern) => StatusCode(409);")]
    [InlineData("public IActionResult Add(Lantern lantern) => new StatusCodeResult(404);")]
    // Problem(…) without a status answers 500; with another or no constant status it is not read.
    [InlineData("public IActionResult Add(Lantern lantern) => Problem(\"taken\");")]
    [InlineData("public IActionResult Add(Lantern lantern) => Problem(statusCode: 409);")]
    [InlineData("public IActionResult Add(Lantern lantern) { var status = lantern.Id == 0 ? 400 : 409; return Problem(statusCode: status); }")]
    // Not the action's own return statement: not read.
    [InlineData("public IActionResult Add(Lantern lantern) => Refuse();\n private IActionResult Refuse() => BadRequest();")]
    [InlineData("public IActionResult Add(Lantern lantern) { IActionResult Refuse() => BadRequest(); return Refuse(); }")]
    [InlineData("public IActionResult Add(Lantern lantern) { var result = BadRequest(); return result; }")]
    public void Any_Other_Answer_Changes_Nothing(string action)
    {
        var result = Extract("", "[HttpPost(\"add\")] " + action);

        Assert.Equal("ValidationProblemDetails", Arm(result, "Add", 400));
        Assert.Equal("required", Errors(result, "ValidationProblemDetails"));
    }

    [Fact]
    public void Without_ApiController_Nothing_Changes()
    {
        var result = Extract("", """
            [HttpPost("add")]
            public IActionResult Add([FromBody] Lantern lantern) => BadRequest();

            [HttpPost("relight")]
            public Results<Ok<Lantern>, NotFound, BadRequest<ValidationProblemDetails>> Relight([FromBody] Lantern lantern) => default!;
            """, attribute: "");

        Assert.Null(Arm(result, "Add", 400));
        Assert.Equal("required", Errors(result, "ValidationProblemDetails"));
    }

    [Theory]
    // The response is turned off: no validation arm.
    [InlineData("services.Configure<ApiBehaviorOptions>(o => o.SuppressModelStateInvalidFilter = true);")]
    // A factory of the backend's own: no arm, SW2009.
    [InlineData("services.Configure<ApiBehaviorOptions>(o => o.InvalidModelStateResponseFactory = c => new BadRequestObjectResult(new ValidationProblemDetails(c.ModelState)));")]
    public void Without_The_Validation_Arm_Nothing_Changes(string options)
    {
        var result = Extract(options, """
            [HttpPost("add")]
            public ActionResult<Lantern> Add(Lantern lantern) => BadRequest();

            [HttpPost("relight")]
            public Results<Ok<Lantern>, NotFound, BadRequest<ValidationProblemDetails>> Relight(Lantern lantern) => default!;
            """);

        Assert.Null(Arm(result, "Add", 400));
        Assert.Equal("required", Errors(result, "ValidationProblemDetails"));
    }

    [Fact]
    public void An_Annotation_Without_A_Type_Already_Has_The_ProblemDetails()
    {
        // [ProducesResponseType(400)] means the body MVC writes (ADR 0019), which covers both answers.
        var result = Extract("", """
            [HttpPost("add"), ProducesResponseType(400)]
            public ActionResult<Lantern> Add(Lantern lantern) => BadRequest();
            """);

        Assert.Equal("ProblemDetails", Arm(result, "Add", 400));
        Assert.Null(Errors(result, "ValidationProblemDetails"));
    }

    [Fact]
    public void Next_To_Another_Body_Of_The_Status_The_Errors_Still_Tell_The_Forms_Apart()
    {
        // The arm has model validation's problem and the denial as forms, told apart by errors,
        // which model validation writes. The empty BadRequest() arrives as a problem without
        // errors, which is neither form: it arrives in the catch-all arm, as before. This
        // operation does not make the member optional.
        var result = Extract("", """
            [HttpPost("add"), ProducesResponseType<Denial>(400)]
            public ActionResult<Lantern> Add(Lantern lantern) => lantern.Id == 0 ? BadRequest() : BadRequest(new Denial("taken"));
            """);

        Assert.Equal("required", Errors(result, "ValidationProblemDetails"));
        var forms = result.Model.Rest.Single().Operations.Single().Responses.Single(r => r.StatusCode == 400).Forms;
        Assert.NotNull(forms);
        Assert.Equal(
            ["ValidationProblemDetails:errors", "Denial:reason"],
            forms.Select(f => ((NamedTypeRef)f.Type).Target.Value.Split('.', '+')[^1] + ":" + ((MemberTest)f.Test!).Member));
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SW2004");
    }

    [Fact]
    public void Elsewhere_The_Errors_Still_Tell_Model_Validations_Problem_Apart_From_Another_Body()
    {
        // Model validation's problem of another operation arrives with its errors, which tell it
        // apart from a denial of the status, although the type has them optional now.
        var result = Extract("", """
            [HttpPost("add")]
            public ActionResult<Lantern> Add(Lantern lantern) => BadRequest();

            [HttpPost("relight"), ProducesResponseType<Denial>(400)]
            public ActionResult<Lantern> Relight(Lantern lantern) => lantern;
            """);

        Assert.Equal("optional", Errors(result, "HttpValidationProblemDetails"));
        var forms = result.Model.Rest.Single().Operations.Single(o => o.Name == "Relight").Responses.Single(r => r.StatusCode == 400).Forms;
        Assert.NotNull(forms);
        Assert.Equal(
            ["ValidationProblemDetails:errors", "Denial:reason"],
            forms.Select(f => ((NamedTypeRef)f.Type).Target.Value.Split('.', '+')[^1] + ":" + ((MemberTest)f.Test!).Member));
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SW2004");
    }

    [Fact]
    public void An_Operation_Without_It_Changes_Nothing()
    {
        var result = Extract("services.AddProblemDetails(); app.UseStatusCodePages();", """
            [HttpPost("add")]
            public ActionResult<Lantern> Add(Lantern lantern) => lantern;
            """);

        Assert.Equal("ValidationProblemDetails", Arm(result, "Add", 400));
        Assert.Equal("required", Errors(result, "ValidationProblemDetails"));
    }
}
