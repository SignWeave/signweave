using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #345: with status code pages that write ProblemDetails, an empty 400 of an action under
/// <c>[ApiController]</c> arrives as a problem without <c>errors</c>, in the arm that model
/// validation types as <c>ValidationProblemDetails</c> (<c>EmptyBadRequestErrorsTests</c> of the
/// .NET adapter measures it). The member is then optional, declared once on
/// <c>HttpValidationProblemDetails</c>, which <c>ValidationProblemDetails</c> keeps deriving from;
/// the arm stays as it is, and nothing warns.
/// </summary>
public sealed class EmptyBadRequestErrorsTests
{
    private const string Pages = "services.AddProblemDetails(); app.UseStatusCodePages();";

    private const string Empty = """
        [HttpPost("add")]
        public Results<Ok<Lantern>, BadRequest> Add(Lantern lantern) => default!;
        """;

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

    [Theory]
    [InlineData("public Results<Ok<Lantern>, BadRequest> Add(Lantern lantern) => default!;")]
    [InlineData("public Task<Results<Ok<Lantern>, NotFound, BadRequest>> Add(Lantern lantern) => default!;")]
    [InlineData("public BadRequest Add(Lantern lantern) => default!;")]
    public void Under_Pages_With_ProblemDetails_An_Empty_400_Makes_The_Errors_Of_The_Validation_Problem_Optional(string action)
    {
        var result = Extract(Pages, "[HttpPost(\"add\")] " + action);

        Assert.Equal("ValidationProblemDetails?", Arm(result, "Add", 400));
        Assert.Equal("optional", Errors(result, "ValidationProblemDetails"));
        Assert.Equal("HttpValidationProblemDetails", BaseOf(result, "ValidationProblemDetails"));
        Assert.Empty(result.Model.Types.OfType<RecordType>().Single(t => t.Name == "ValidationProblemDetails").Fields);
        Assert.DoesNotContain(result.Diagnostics, d => d.Code is "SW2004" or "SW2029");
    }

    [Theory]
    [InlineData("")]
    [InlineData("app.UseStatusCodePages();")]
    [InlineData("services.AddProblemDetails();")]
    public void Without_Pages_That_Write_ProblemDetails_Nothing_Changes(string setup)
    {
        var result = Extract(setup, Empty);

        Assert.Equal("ValidationProblemDetails?", Arm(result, "Add", 400));
        Assert.Equal("required", Errors(result, "ValidationProblemDetails"));
        Assert.Equal("HttpValidationProblemDetails", BaseOf(result, "ValidationProblemDetails"));
    }

    [Fact]
    public void The_Config_Key_For_Empty_Error_Bodies_Counts_Like_The_Calls()
    {
        var result = SymbolExtractor.ExtractFromCompilation(
            CompilationFixture.Build($$"""
                using Microsoft.AspNetCore.Http.HttpResults;
                using Microsoft.AspNetCore.Mvc;
                namespace Lanterns;
                public sealed record Lantern(int Id, string Title);
                [ApiController, Route("lanterns")]
                public sealed class LanternsController : ControllerBase
                {
                    {{Empty}}
                }
                """),
            new ExtractionOptions
            {
                GeneratorVersion = "0.1.0-test",
                SourceProjectName = "Lanterns",
                Target = "typescript",
                Config = SignWeave.Config.ConfigLoader.Parse("responses:\n  emptyErrorBody: problemDetails\n"),
            });

        Assert.Equal("optional", Errors(result, "ValidationProblemDetails"));
    }

    [Fact]
    public void BadRequestResult_As_The_Return_Type_Has_The_ProblemDetails_Arm_Already()
    {
        // MVC's client error mapping writes BadRequestResult as a ProblemDetails in every set-up
        // (measured), and its arm describes the validation problem too. A BadRequest() in the
        // code of an untyped result is #351's (MvcBadRequestErrorsTests).
        var result = Extract(Pages, "[HttpPost(\"add\")] public BadRequestResult Add(Lantern lantern) => default!;");

        Assert.Equal("ProblemDetails?", Arm(result, "Add", 400));
        // Not in the model at all.
        Assert.Null(Errors(result, "ValidationProblemDetails"));
    }

    [Theory]
    [InlineData("ValidationProblemDetails")]
    [InlineData("HttpValidationProblemDetails")]
    public void An_Annotation_Of_The_Validation_Problem_Next_To_The_Empty_400_Keeps_The_Union_Of_Issue_334(string problem)
    {
        // The annotation is a body of the action next to its empty BadRequest: the filled answer
        // has the pages' ProblemDetails as a form of its own, which the validation problem cannot
        // be told apart from (a union, as before, named once for the run with SW2038 since #358).
        // Nothing arrives under a required errors, so this rule leaves the member as it is.
        var result = Extract(Pages, $$"""
            [HttpPost("add"), ProducesResponseType<{{problem}}>(400)]
            public Results<Ok<Lantern>, BadRequest> Add(Lantern lantern) => default!;
            """);

        Assert.Equal("ProblemDetails|" + problem + "?", Arm(result, "Add", 400));
        Assert.Equal("required", Errors(result, problem));
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SW2004");
        Assert.Contains(result.Diagnostics, d => d.Code == "SW2038");
    }

    [Fact]
    public void An_Operation_Without_An_Empty_400_Changes_Nothing()
    {
        var result = Extract(Pages, """
            [HttpPost("relight")]
            public Results<Ok<Lantern>, NotFound> Relight(Lantern lantern) => default!;
            """);

        Assert.Equal("ValidationProblemDetails", Arm(result, "Relight", 400));
        Assert.Equal("required", Errors(result, "ValidationProblemDetails"));
    }

    [Theory]
    // The response is turned off: no validation arm.
    [InlineData("services.Configure<ApiBehaviorOptions>(o => o.SuppressModelStateInvalidFilter = true);")]
    // A factory of the backend's own: no arm, SW2009.
    [InlineData("services.Configure<ApiBehaviorOptions>(o => o.InvalidModelStateResponseFactory = c => new BadRequestObjectResult(new ValidationProblemDetails(c.ModelState)));")]
    public void Without_The_Validation_Arm_Nothing_Changes(string options)
    {
        var result = Extract(Pages + " " + options, Empty + """

            [HttpPost("relight")]
            public Results<Ok<Lantern>, NotFound, BadRequest<ValidationProblemDetails>> Relight(Lantern lantern) => default!;
            """);

        Assert.Equal("ProblemDetails?", Arm(result, "Add", 400));
        Assert.Equal("required", Errors(result, "ValidationProblemDetails"));
    }

    [Fact]
    public void Without_ApiController_Nothing_Changes()
    {
        var result = Extract(Pages, """
            [HttpPost("add")]
            public Results<Ok<Lantern>, BadRequest> Add([FromBody] Lantern lantern) => default!;

            [HttpPost("relight")]
            public Results<Ok<Lantern>, NotFound, BadRequest<ValidationProblemDetails>> Relight([FromBody] Lantern lantern) => default!;
            """, attribute: "");

        Assert.Equal("ProblemDetails?", Arm(result, "Add", 400));
        Assert.Equal("required", Errors(result, "ValidationProblemDetails"));
    }

    [Fact]
    public void The_Typed_Validation_Problem_Next_To_The_Empty_BadRequest_Is_Left_To_Issue_343()
    {
        // Results<Ok<T>, BadRequest, ValidationProblem> under both calls: the typed validation
        // problem alone, whose errors are optional (#343); this rule adds nothing to it. The
        // ValidationProblemDetails of model validation is no form of that arm.
        var result = Extract(Pages, """
            [HttpPost("check")]
            public Results<Ok<Lantern>, BadRequest, ValidationProblem> Check(Lantern lantern) => default!;
            """);

        Assert.Equal("HttpValidationProblemDetails?", Arm(result, "Check", 400));
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SW2004");
        Assert.Null(Errors(result, "ValidationProblemDetails"));
    }

    [Fact]
    public void With_Both_Rules_Both_Types_Have_Their_Errors_Optional_And_Keep_Their_Hierarchy()
    {
        var result = Extract(Pages, Empty + """

            [HttpPost("check")]
            public Results<Ok<Lantern>, ValidationProblem> Check(int id) => default!;
            """);

        Assert.Equal("optional", Errors(result, "ValidationProblemDetails"));
        Assert.Equal("optional", Errors(result, "HttpValidationProblemDetails"));
        Assert.Equal("HttpValidationProblemDetails", BaseOf(result, "ValidationProblemDetails"));
    }

    [Fact]
    public void With_This_Rule_Alone_The_Base_Has_Its_Errors_Optional_As_Well()
    {
        // One member, declared on HttpValidationProblemDetails: an operation that answers that
        // type has it optional as well.
        var result = Extract(Pages, Empty + """

            [HttpPost("refuse")]
            public BadRequest<HttpValidationProblemDetails> Refuse() => default!;
            """);

        Assert.Equal("optional", Errors(result, "HttpValidationProblemDetails"));
        Assert.Equal("HttpValidationProblemDetails", BaseOf(result, "ValidationProblemDetails"));
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SW2029");
    }

    [Fact]
    public void Elsewhere_The_Errors_Still_Tell_Model_Validations_Problem_Apart_From_Another_Body()
    {
        // The filled empty 400 is the only body of its arm. Model validation's problem of another
        // operation arrives with its errors, which tell it apart from a lamp of the status,
        // although the type has them optional now.
        var result = Extract(Pages, Empty + """

            public sealed record Lamp(int Id, string Shade);

            [HttpPost("relight")]
            [ProducesResponseType<Lamp>(400)]
            public Results<Ok<Lantern>, NotFound> Relight(Lantern lantern) => default!;
            """);

        Assert.Equal("optional", Errors(result, "HttpValidationProblemDetails"));
        Assert.Equal("ValidationProblemDetails?", Arm(result, "Add", 400));
        var forms = result.Model.Rest.Single().Operations.Single(o => o.Name == "Relight").Responses.Single(r => r.StatusCode == 400).Forms;
        Assert.NotNull(forms);
        Assert.Equal(
            ["ValidationProblemDetails:errors", "Lamp:id"],
            forms.Select(f => ((NamedTypeRef)f.Type).Target.Value.Split('.', '+')[^1] + ":" + ((MemberTest)f.Test!).Member));
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SW2004");
    }
}
