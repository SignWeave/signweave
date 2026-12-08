using SignWeave.Config;
using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #334: an action that answers one error status empty (<c>TypedResults.Unauthorized()</c>,
/// <c>TypedResults.NotFound()</c>) and with a body something else types. Status code pages with
/// <c>AddProblemDetails()</c> fill the empty answer with a <c>ProblemDetails</c>, so the arm has
/// both bodies (ADR 0032, addendum), which a client tells apart where it can (ADR 0038).
/// </summary>
public sealed class EmptyErrorArmTests
{
    private const string ProblemDetailsPages = "services.AddProblemDetails(); app.UseStatusCodePages();";

    private const string Types = """
        public sealed record Lantern(int Id, string Name);
        public sealed record DenialProblem(string Flavor, string Reason);
        public sealed class RefusalProblem : ProblemDetails { public required string Flavor { get; init; } }

        public sealed class Denied(DenialProblem body) : IResult, IEndpointMetadataProvider
        {
            public Task ExecuteAsync(HttpContext httpContext) => Task.CompletedTask;
            public static void PopulateMetadata(MethodInfo method, EndpointBuilder builder) =>
                builder.Metadata.Add(new ProducesResponseTypeMetadata(401, typeof(DenialProblem), ["application/json"]));
        }

        public sealed class DeniedProblem(DenialProblem body) : IResult, IEndpointMetadataProvider
        {
            public Task ExecuteAsync(HttpContext httpContext) => Task.CompletedTask;
            public static void PopulateMetadata(MethodInfo method, EndpointBuilder builder) =>
                builder.Metadata.Add(new ProducesResponseTypeMetadata(401, typeof(DenialProblem), ["application/problem+json"]));
        }

        public static class KioskProblemConventions
        {
            [ProducesResponseType(typeof(DenialProblem), 404, "application/problem+json")]
            [ApiConventionNameMatch(ApiConventionNameMatchBehavior.Prefix)]
            public static void Find(
                [ApiConventionNameMatch(ApiConventionNameMatchBehavior.Any)]
                [ApiConventionTypeMatch(ApiConventionTypeMatchBehavior.Any)]
                object id)
            {
            }
        }

        public static class KioskConventions
        {
            [ProducesResponseType(typeof(DenialProblem), 404)]
            [ApiConventionNameMatch(ApiConventionNameMatchBehavior.Prefix)]
            public static void Find(
                [ApiConventionNameMatch(ApiConventionNameMatchBehavior.Any)]
                [ApiConventionTypeMatch(ApiConventionTypeMatchBehavior.Any)]
                object id)
            {
            }
        }
        """;

    private const string Controllers = """
        [ApiController, Route("lanterns")]
        public sealed class LanternsController : ControllerBase
        {
            [HttpPost("{id:int}/unlock")]
            [ProducesResponseType<DenialProblem>(401, "application/problem+json")]
            public Results<Ok<Lantern>, UnauthorizedHttpResult, JsonHttpResult<DenialProblem>> Unlock(int id) => default!;

            [HttpPost("{id:int}/unlock-json")]
            [ProducesResponseType<DenialProblem>(401)]
            public Results<Ok<Lantern>, UnauthorizedHttpResult, JsonHttpResult<DenialProblem>> UnlockJson(int id) => default!;

            [HttpGet("{id:int}")]
            [ProducesResponseType<DenialProblem>(404)]
            public Results<Ok<Lantern>, NotFound, JsonHttpResult<DenialProblem>> Get(int id) => default!;

            [HttpPost("{id:int}/refuse")]
            [ProducesResponseType<RefusalProblem>(401)]
            public Results<Ok<Lantern>, UnauthorizedHttpResult, JsonHttpResult<RefusalProblem>> Refuse(int id) => default!;

            [HttpPost("{id:int}/pass")]
            public Results<Ok<Lantern>, UnauthorizedHttpResult, Denied> Pass(int id) => default!;

            [HttpGet("{id:int}/seek")]
            public Results<Ok<Lantern>, NotFound> Seek(int id) => default!;

            // An empty 400 next to the 400 of model validation, the only body of that status.
            [HttpPost("rename")]
            public Results<Ok<Lantern>, BadRequest> Rename(Lantern lantern) => default!;

            // An empty 400 next to a body of the action and the 400 of model validation.
            [HttpPost("relabel")]
            [ProducesResponseType<DenialProblem>(400)]
            public Results<Ok<Lantern>, BadRequest, JsonHttpResult<DenialProblem>> Relabel(Lantern lantern) => default!;

            // A body the action declares, without an empty answer of its own.
            [HttpGet("{id:int}/own")]
            public Results<Ok<Lantern>, NotFound<DenialProblem>> Own(int id) => default!;
        }

        [ApiController, Route("shelf")]
        [ProducesResponseType<DenialProblem>(404)]
        public sealed class ShelfController : ControllerBase
        {
            [HttpGet("{id:int}")]
            public Results<Ok<Lantern>, NotFound, JsonHttpResult<DenialProblem>> Get(int id) => default!;
        }

        [ApiController, Route("vault"), ApiConventionType(typeof(KioskConventions))]
        public sealed class VaultController : ControllerBase
        {
            [HttpGet("{id:int}")]
            public Results<Ok<Lantern>, NotFound, JsonHttpResult<DenialProblem>> FindLantern(int id) => default!;
        }

        [ApiController, Route("ledger")]
        public sealed class LedgerController : ControllerBase
        {
            // Both answers of the status are members of the return type.
            [HttpGet("{id:int}")]
            public Results<Ok<Lantern>, NotFound, NotFound<DenialProblem>> Get(int id) => default!;

            [HttpPost("{id:int}/check")]
            public Results<Ok<Lantern>, BadRequest, ValidationProblem> Check(int id) => default!;

            [HttpPost("{id:int}/take")]
            public Results<Ok<Lantern>, Conflict> Take(int id) => default!;

            // The any-type next to the empty answer reads the pages' problem as it is.
            [HttpGet("{id:int}/any")]
            [ProducesResponseType<object>(404)]
            public Results<Ok<Lantern>, NotFound, JsonHttpResult<object>> Any(int id) => default!;

            // The second content type of the annotation is problem JSON.
            [HttpGet("{id:int}/both")]
            [ProducesResponseType(typeof(DenialProblem), 404, "application/json", "application/problem+json")]
            public Results<Ok<Lantern>, NotFound, JsonHttpResult<DenialProblem>> Both(int id) => default!;

            // The annotation names no content type; a return statement writes problem JSON.
            [HttpPost("{id:int}/sneak")]
            [ProducesResponseType<DenialProblem>(401)]
            public Results<Ok<Lantern>, UnauthorizedHttpResult, JsonHttpResult<DenialProblem>> Sneak(int id)
            {
                if (id == 0)
                    return TypedResults.Unauthorized();
                if (id == 1)
                    return TypedResults.Json(new DenialProblem("bitter", "Denied"), contentType: "application/problem+json", statusCode: 401);
                return TypedResults.Ok(new Lantern(id, "Lantern"));
            }

            // The same with a status that is no constant: it may be any error status.
            [HttpPost("{id:int}/sneak-any")]
            [ProducesResponseType<DenialProblem>(401)]
            public Results<Ok<Lantern>, UnauthorizedHttpResult, JsonHttpResult<DenialProblem>> SneakAny(int id, int code)
            {
                if (id == 0)
                    return TypedResults.Unauthorized();
                return TypedResults.Json(new DenialProblem("bitter", "Denied"), contentType: "application/problem+json", statusCode: code);
            }

            // An MVC object result whose initializer adds problem JSON to its content types.
            [HttpPost("{id:int}/object")]
            [ProducesResponseType<Lantern>(200)]
            [ProducesResponseType(typeof(void), 401)]
            [ProducesResponseType<DenialProblem>(401)]
            public IActionResult Object(int id)
            {
                if (id == 0)
                    return Unauthorized();
                return new ObjectResult(new DenialProblem("bitter", "Denied")) { StatusCode = 401, ContentTypes = { "application/problem+json" } };
            }

            // A result type of the backend whose metadata names problem JSON.
            [HttpPost("{id:int}/pass")]
            public Results<Ok<Lantern>, UnauthorizedHttpResult, DeniedProblem> Pass(int id) => default!;
        }

        [ApiController, Route("desk"), Produces("application/problem+json")]
        public sealed class DeskController : ControllerBase
        {
            [HttpGet("{id:int}")]
            [ProducesResponseType<DenialProblem>(404)]
            public Results<Ok<Lantern>, NotFound, JsonHttpResult<DenialProblem>> Get(int id) => default!;
        }

        [ApiController, Route("cellar"), ApiConventionType(typeof(KioskProblemConventions))]
        public sealed class CellarController : ControllerBase
        {
            [HttpGet("{id:int}")]
            public Results<Ok<Lantern>, NotFound, JsonHttpResult<DenialProblem>> FindLantern(int id) => default!;
        }

        [ApiController, Route("gate"), Authorize]
        public sealed class GateController : ControllerBase
        {
            // The middleware's 401 and the action's own empty one, next to a body of the action.
            [HttpPost("{id:int}")]
            [ProducesResponseType<DenialProblem>(401)]
            public Results<Ok<Lantern>, UnauthorizedHttpResult, JsonHttpResult<DenialProblem>> Open(int id) => default!;
        }
        """;

    private static ExtractionResult Extract(string setup, string? yaml = null)
    {
        var compilation = CompilationFixture.Build($$"""
            using System;
            using System.Reflection;
            using System.Threading.Tasks;
            using Microsoft.AspNetCore.Authorization;
            using Microsoft.AspNetCore.Builder;
            using Microsoft.AspNetCore.Http;
            using Microsoft.AspNetCore.Http.HttpResults;
            using Microsoft.AspNetCore.Http.Metadata;
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.AspNetCore.Mvc.ApiExplorer;
            using Microsoft.Extensions.DependencyInjection;

            namespace Kiosk;

            {{Types}}

            public static class Startup
            {
                public static void Configure(IServiceCollection services, WebApplication app)
                {
                    services.AddControllers();
                    {{setup}}
                }
            }

            {{Controllers}}
            """);
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));

        return SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Kiosk",
            Target = "typescript",
            Config = yaml is null ? null : ConfigLoader.Parse(yaml),
        });
    }

    private static RestOperation Operation(ExtractionResult result, string resource, string operation)
        => result.Model.Rest.Single(r => r.Name == resource).Operations.Single(o => o.Name == operation);

    /// <summary>The arm of a status as <c>Body|Body?</c>, <c>?</c> behind an optional body; null where the status has no arm.</summary>
    private static string? Arm(ExtractionResult result, string resource, string operation, int status)
        => Operation(result, resource, operation).Responses.SingleOrDefault(r => r.StatusCode == status) is not { } arm
            ? null
            : arm.BodyTypes.Count == 0
                ? ""
                : string.Join("|", arm.BodyTypes.Select(t => t is NamedTypeRef named ? named.Target.Value.Split('.')[^1] : "object")) + (arm.IsBodyOptional ? "?" : "");

    /// <summary>How a client tells the forms of an arm apart, e.g. <c>ProblemDetails:ProblemContentTypeTest DenialProblem:MemberTest</c>; null for an arm it does not split.</summary>
    private static string? Forms(ExtractionResult result, string resource, string operation, int status)
        => Operation(result, resource, operation).Responses.Single(r => r.StatusCode == status).Forms is { } forms
            ? string.Join(" ", forms.Select(f => $"{((NamedTypeRef)f.Type).Target.Value.Split('.')[^1]}:{f.Test?.GetType().Name ?? "default"}"))
            : null;

    private static IEnumerable<string> Merged(ExtractionResult result)
        => result.Diagnostics.Where(d => d.Code == "SW2004").Select(d => d.Subject).Order(StringComparer.Ordinal);

    [Fact]
    public void The_Empty_Answer_Gets_The_ProblemDetails_Next_To_The_Annotated_Body()
    {
        var result = Extract(ProblemDetailsPages);

        // Written as JSON, the annotated body is told apart from the pages' problem by the content type.
        Assert.Equal("ProblemDetails|DenialProblem?", Arm(result, "Lanterns", "UnlockJson", 401));
        Assert.Equal("ProblemDetails:ProblemContentTypeTest DenialProblem:MemberTest", Forms(result, "Lanterns", "UnlockJson", 401));
        Assert.Equal("ProblemDetails|DenialProblem?", Arm(result, "Lanterns", "Get", 404));
        Assert.Equal("ProblemDetails:ProblemContentTypeTest DenialProblem:MemberTest", Forms(result, "Lanterns", "Get", 404));
    }

    [Fact]
    public void A_Body_The_Annotation_Declares_As_Problem_Json_Is_Not_Told_Apart_By_The_Content_Type()
    {
        // The issue's action: the annotation says the DenialProblem is written as
        // application/problem+json, so that content type does not tell it from the pages' problem.
        var result = Extract(ProblemDetailsPages);

        Assert.Equal("ProblemDetails|DenialProblem?", Arm(result, "Lanterns", "Unlock", 401));
        Assert.Null(Forms(result, "Lanterns", "Unlock", 401));
        Assert.Contains("Lanterns.Unlock", Merged(result));
    }

    [Fact]
    public void A_Body_Derived_From_ProblemDetails_Is_Not_Told_Apart_And_Warns()
    {
        var result = Extract(ProblemDetailsPages);

        Assert.Equal("ProblemDetails|RefusalProblem?", Arm(result, "Lanterns", "Refuse", 401));
        Assert.Null(Forms(result, "Lanterns", "Refuse", 401));
        Assert.Contains("Lanterns.Refuse", Merged(result));
    }

    [Fact]
    public void A_Controller_Annotation_An_Api_Convention_And_A_Result_Type_Of_The_Backend_Are_Read_Alike()
    {
        var result = Extract(ProblemDetailsPages);

        Assert.Equal("ProblemDetails|DenialProblem?", Arm(result, "Shelf", "Get", 404));
        Assert.Equal("ProblemDetails:ProblemContentTypeTest DenialProblem:MemberTest", Forms(result, "Shelf", "Get", 404));
        Assert.Equal("ProblemDetails|DenialProblem?", Arm(result, "Vault", "FindLantern", 404));
        Assert.Equal("ProblemDetails:ProblemContentTypeTest DenialProblem:MemberTest", Forms(result, "Vault", "FindLantern", 404));
        Assert.Equal("ProblemDetails|DenialProblem?", Arm(result, "Lanterns", "Pass", 401));
        Assert.Equal("ProblemDetails:ProblemContentTypeTest DenialProblem:MemberTest", Forms(result, "Lanterns", "Pass", 401));
    }

    [Fact]
    public void A_Global_Declaration_Of_The_Same_Body_Gives_The_Same_Arm()
    {
        var result = Extract(ProblemDetailsPages, "responses:\n  global:\n    - type: Kiosk.DenialProblem\n      statuses: [404]\n");

        // The global body joins the action's empty answer (#261), its own body or both: one arm.
        Assert.Equal("ProblemDetails|DenialProblem?", Arm(result, "Lanterns", "Get", 404));
        Assert.Equal("ProblemDetails|DenialProblem?", Arm(result, "Lanterns", "Seek", 404));
        Assert.Equal("ProblemDetails|DenialProblem?", Arm(result, "Shelf", "Get", 404));
        // The return type's own body of the status is the global one: the empty member is still filled.
        Assert.Equal("ProblemDetails|DenialProblem?", Arm(result, "Ledger", "Get", 404));
        Assert.Equal(Forms(result, "Lanterns", "Seek", 404), Forms(result, "Lanterns", "Get", 404));
        Assert.Equal(Forms(result, "Lanterns", "Seek", 404), Forms(result, "Ledger", "Get", 404));
    }

    [Fact]
    public void An_Empty_Member_Of_The_Return_Type_Next_To_A_Typed_One_Of_The_Same_Status_Gets_The_ProblemDetails()
    {
        var result = Extract(ProblemDetailsPages);

        Assert.Equal("ProblemDetails|DenialProblem?", Arm(result, "Ledger", "Get", 404));
        Assert.Equal("ProblemDetails:ProblemContentTypeTest DenialProblem:MemberTest", Forms(result, "Ledger", "Get", 404));
    }

    [Fact]
    public void An_Empty_BadRequest_Next_To_A_ValidationProblem_Is_Not_Told_Apart_And_Warns()
    {
        // Pages declared by the config key, without AddProblemDetails(): the validation problem
        // arrives with its errors, the pages' problem without. Both are problem JSON, and a
        // ProblemDetails may have any member (ADR 0038). The pair is named once for the run
        // (SW2038, #358), not per operation.
        var result = Extract("", "responses:\n  emptyErrorBody: problemDetails\n");

        Assert.Equal("ProblemDetails|HttpValidationProblemDetails?", Arm(result, "Ledger", "Check", 400));
        Assert.Null(Forms(result, "Ledger", "Check", 400));
        Assert.DoesNotContain("Ledger.Check", Merged(result));
        Assert.Contains("Ledger.Check (400)", Assert.Single(result.Diagnostics, d => d.Code == "SW2038").Message);
    }

    [Fact]
    public void Under_AddProblemDetails_An_Empty_BadRequest_Next_To_A_ValidationProblem_Is_The_ValidationProblem()
    {
        // There the validation problem arrives without its errors too (#343), which are then
        // optional: HttpValidationProblemDetails is either answer, and nothing warns.
        var result = Extract(ProblemDetailsPages);

        Assert.Equal("HttpValidationProblemDetails?", Arm(result, "Ledger", "Check", 400));
        Assert.DoesNotContain("Ledger.Check", Merged(result));
    }

    [Fact]
    public void A_Body_Of_The_Any_Type_Next_To_The_Empty_Answer_Stays_As_It_Is_Without_A_Warning()
    {
        var result = Extract(ProblemDetailsPages);

        Assert.Equal("object?", Arm(result, "Ledger", "Any", 404));
        Assert.DoesNotContain("Ledger.Any", Merged(result));
    }

    /// <summary>
    /// The second content type of an annotation, a constant content type of <c>TypedResults.Json</c>
    /// in a return statement (also with a status that is no constant), an MVC object result's
    /// <c>ContentTypes</c>, a result type's metadata, <c>[Produces]</c> on the controller and an
    /// API convention.
    /// </summary>
    [Theory]
    [InlineData("Ledger", "Both", 404)]
    [InlineData("Ledger", "Sneak", 401)]
    [InlineData("Ledger", "SneakAny", 401)]
    [InlineData("Ledger", "Object", 401)]
    [InlineData("Ledger", "Pass", 401)]
    [InlineData("Desk", "Get", 404)]
    [InlineData("Cellar", "FindLantern", 404)]
    public void Problem_Json_The_Source_Names_Is_Not_Taken_As_The_Pages_Content_Type(string resource, string operation, int status)
    {
        var result = Extract(ProblemDetailsPages);

        Assert.Equal("ProblemDetails|DenialProblem?", Arm(result, resource, operation, status));
        Assert.Null(Forms(result, resource, operation, status));
        Assert.Contains($"{resource}.{operation}", Merged(result));
    }

    [Fact]
    public void A_Global_Filter_That_Names_Problem_Json_Is_Not_Told_Apart_By_The_Content_Type()
    {
        const string filter = """services.AddControllers(o => o.Filters.Add(new ProducesResponseTypeAttribute<DenialProblem>(409, "application/problem+json")));""";
        var result = Extract(ProblemDetailsPages + " " + filter);

        Assert.Equal("ProblemDetails|DenialProblem?", Arm(result, "Ledger", "Take", 409));
        Assert.Null(Forms(result, "Ledger", "Take", 409));
        Assert.Contains("Ledger.Take", Merged(result));

        // The same filter without the content type: written as JSON, told apart.
        var json = Extract(ProblemDetailsPages + " " + filter.Replace(", \"application/problem+json\"", "", StringComparison.Ordinal));
        Assert.Equal("ProblemDetails|DenialProblem?", Arm(json, "Ledger", "Take", 409));
        Assert.Equal("ProblemDetails:ProblemContentTypeTest DenialProblem:MemberTest", Forms(json, "Ledger", "Take", 409));
    }

    [Fact]
    public void The_Middleware_s_401_Next_To_The_Action_s_Empty_One_Gets_The_ProblemDetails_As_Well()
    {
        var result = Extract(ProblemDetailsPages);

        Assert.Equal("ProblemDetails|DenialProblem?", Arm(result, "Gate", "Open", 401));
    }

    [Fact]
    public void What_Has_No_Empty_Answer_Next_To_A_Body_Stays_As_It_Was()
    {
        var result = Extract(ProblemDetailsPages);

        Assert.Equal("DenialProblem", Arm(result, "Lanterns", "Own", 404));
        Assert.Equal("ProblemDetails?", Arm(result, "Lanterns", "Seek", 404));
        // The validation body is no body of the action: the empty 400 next to it is as before.
        Assert.Equal("ValidationProblemDetails?", Arm(result, "Lanterns", "Rename", 400));
    }

    [Fact]
    public void An_Empty_400_Next_To_A_Body_Of_The_Action_And_The_Validation_Body_Has_All_Three()
    {
        var result = Extract(ProblemDetailsPages);

        Assert.Equal("ProblemDetails|DenialProblem|ValidationProblemDetails?", Arm(result, "Lanterns", "Relabel", 400));
        // The pages' problem and the validation problem are both problem JSON, and a
        // ProblemDetails may have any member: nothing tells them apart (ADR 0038).
        Assert.Null(Forms(result, "Lanterns", "Relabel", 400));
        Assert.Contains("Lanterns.Relabel", Merged(result));
    }

    [Theory]
    [InlineData("services.AddProblemDetails();")]
    [InlineData("app.UseStatusCodePages();")]
    [InlineData("")]
    public void Without_Status_Code_Pages_That_Write_ProblemDetails_The_Arm_Is_The_Annotated_Body_Optional(string setup)
    {
        var result = Extract(setup);

        Assert.Equal("DenialProblem?", Arm(result, "Lanterns", "Unlock", 401));
        Assert.Equal("DenialProblem?", Arm(result, "Lanterns", "UnlockJson", 401));
        Assert.Equal("DenialProblem?", Arm(result, "Lanterns", "Get", 404));
        Assert.Equal("RefusalProblem?", Arm(result, "Lanterns", "Refuse", 401));
        Assert.Equal("DenialProblem?", Arm(result, "Shelf", "Get", 404));
        Assert.Equal("DenialProblem?", Arm(result, "Vault", "FindLantern", 404));
        Assert.Equal("DenialProblem?", Arm(result, "Lanterns", "Pass", 401));
        Assert.Equal("DenialProblem?", Arm(result, "Gate", "Open", 401));
        Assert.Equal("", Arm(result, "Lanterns", "Seek", 404));
        Assert.Equal("DenialProblem?", Arm(result, "Ledger", "Get", 404));
        Assert.Equal("DenialProblem?", Arm(result, "Ledger", "Both", 404));
        Assert.Equal("DenialProblem?", Arm(result, "Ledger", "Sneak", 401));
        Assert.Equal("DenialProblem?", Arm(result, "Desk", "Get", 404));
        Assert.Equal("DenialProblem?", Arm(result, "Cellar", "FindLantern", 404));
        Assert.Equal("object?", Arm(result, "Ledger", "Any", 404));
        Assert.Empty(Merged(result));
    }
}
