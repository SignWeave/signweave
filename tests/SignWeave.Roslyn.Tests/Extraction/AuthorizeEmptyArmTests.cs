using SignWeave.Config;
using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #344: the empty 401 or 403 the authorization middleware answers for an operation under
/// <c>[Authorize]</c> or app-wide authorization, next to a body something else types for that
/// status. Status code pages with <c>AddProblemDetails()</c> fill the middleware's answer with a
/// <c>ProblemDetails</c>, so the arm has both bodies (ADR 0032, addendum of 2026-12-06), which a
/// client tells apart where it can (ADR 0038). The same as #334 for an empty answer of the action.
/// </summary>
public sealed class AuthorizeEmptyArmTests
{
    private const string ProblemDetailsPages = "services.AddProblemDetails(); app.UseStatusCodePages();";

    private const string FallbackPolicy = "services.AddAuthorization(o => o.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());";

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

        public static class KioskConventions
        {
            [ProducesResponseType(typeof(DenialProblem), 401)]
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
        [ApiController, Route("vault"), Authorize]
        public sealed class VaultController : ControllerBase
        {
            // The issue's action: the middleware's 401 next to an annotated body.
            [HttpGet("{id:int}")]
            [ProducesResponseType<DenialProblem>(401)]
            public Results<Ok<Lantern>, JsonHttpResult<DenialProblem>> Get(int id) => default!;

            // The annotation says the body is written as problem JSON.
            [HttpGet("{id:int}/seal")]
            [ProducesResponseType<DenialProblem>(401, "application/problem+json")]
            public Results<Ok<Lantern>, JsonHttpResult<DenialProblem>> Seal(int id) => default!;

            // A body derived from ProblemDetails.
            [HttpGet("{id:int}/refuse")]
            [ProducesResponseType<RefusalProblem>(401)]
            public Results<Ok<Lantern>, JsonHttpResult<RefusalProblem>> Refuse(int id) => default!;

            // A policy: 401 and 403, the 403 annotated.
            [HttpPost("{id:int}/guard")]
            [Authorize(Policy = "keeper")]
            [ProducesResponseType<DenialProblem>(403)]
            public Results<Ok<Lantern>, JsonHttpResult<DenialProblem>> Guard(int id) => default!;

            // A result type of the backend's own, a member of Results<…>, that says its 401.
            [HttpPost("{id:int}/pass")]
            public Results<Ok<Lantern>, Denied> Pass(int id) => default!;

            // Nothing types the 401: the derived arm alone.
            [HttpGet("{id:int}/plain")]
            public Results<Ok<Lantern>, NotFound> Plain(int id) => default!;

            // The action answers 401 empty as well (#334): unchanged.
            [HttpPost("{id:int}/open")]
            [ProducesResponseType<DenialProblem>(401)]
            public Results<Ok<Lantern>, UnauthorizedHttpResult, JsonHttpResult<DenialProblem>> Open(int id) => default!;

            // Anonymous: the middleware never answers 401, the annotated body is all there is.
            [HttpGet("{id:int}/free")]
            [AllowAnonymous]
            [ProducesResponseType<DenialProblem>(401)]
            public Results<Ok<Lantern>, JsonHttpResult<DenialProblem>> Free(int id) => default!;

            // The any-type reads the pages' problem as it is.
            [HttpGet("{id:int}/any")]
            [ProducesResponseType<object>(401)]
            public Results<Ok<Lantern>, JsonHttpResult<object>> Any(int id) => default!;
        }

        [ApiController, Route("shelf"), Authorize]
        [ProducesResponseType<DenialProblem>(401)]
        public sealed class ShelfController : ControllerBase
        {
            [HttpGet("{id:int}")]
            public Results<Ok<Lantern>, JsonHttpResult<DenialProblem>> Get(int id) => default!;
        }

        [ApiController, Route("cellar"), Authorize, ApiConventionType(typeof(KioskConventions))]
        public sealed class CellarController : ControllerBase
        {
            [HttpGet("{id:int}")]
            public Results<Ok<Lantern>, JsonHttpResult<DenialProblem>> FindLantern(int id) => default!;
        }

        [ApiController, Route("rack")]
        public sealed class RackController : ControllerBase
        {
            // Roles: a requirement, so 401 and 403; the 403 annotated.
            [HttpGet("{id:int}/roles")]
            [Authorize(Roles = "keeper")]
            [ProducesResponseType<DenialProblem>(403)]
            public Results<Ok<Lantern>, JsonHttpResult<DenialProblem>> Roles(int id) => default!;

            // Only schemes: 401 alone, so the annotated 403 is the action's own.
            [HttpGet("{id:int}/schemes")]
            [Authorize(AuthenticationSchemes = "Caller")]
            [ProducesResponseType<DenialProblem>(401)]
            [ProducesResponseType<DenialProblem>(403)]
            public Results<Ok<Lantern>, JsonHttpResult<DenialProblem>> Schemes(int id) => default!;

            // A typed 403 where nothing derives one.
            [HttpGet("{id:int}/lone")]
            [Authorize]
            [ProducesResponseType<DenialProblem>(403)]
            public Results<Ok<Lantern>, JsonHttpResult<DenialProblem>> Lone(int id) => default!;

            // A challenge of the action is a navigation, no arm (#335).
            [HttpGet("{id:int}/challenge")]
            [Authorize]
            [ProducesResponseType<DenialProblem>(401)]
            public Results<Ok<Lantern>, ChallengeHttpResult, JsonHttpResult<DenialProblem>> Challenge(int id) => default!;

            // The 400 of model validation next to the split 401.
            [HttpPost("validate")]
            [Authorize]
            [ProducesResponseType<DenialProblem>(401)]
            public Results<Ok<Lantern>, JsonHttpResult<DenialProblem>> Validate(Lantern lantern) => default!;
        }

        [Authorize]
        public abstract class GuardedController : ControllerBase
        {
        }

        // [Authorize] on a base controller.
        [ApiController, Route("annex")]
        public sealed class AnnexController : GuardedController
        {
            [HttpGet("{id:int}")]
            [ProducesResponseType<DenialProblem>(401)]
            public Results<Ok<Lantern>, JsonHttpResult<DenialProblem>> Get(int id) => default!;
        }

        // The policy on the action, the body annotated on the controller.
        [ApiController, Route("hall"), ProducesResponseType<DenialProblem>(403)]
        public sealed class HallController : ControllerBase
        {
            [HttpGet("{id:int}")]
            [Authorize(Policy = "keeper")]
            public Results<Ok<Lantern>, JsonHttpResult<DenialProblem>> Get(int id) => default!;
        }

        // No authorization metadata of its own: guarded by a fallback policy where one is set.
        [ApiController, Route("ledger")]
        public sealed class LedgerController : ControllerBase
        {
            [HttpGet("{id:int}/both")]
            [ProducesResponseType<DenialProblem>(401)]
            [ProducesResponseType<DenialProblem>(403)]
            public Results<Ok<Lantern>, JsonHttpResult<DenialProblem>> Both(int id) => default!;

            [HttpGet("{id:int}")]
            [ProducesResponseType<DenialProblem>(401)]
            public Results<Ok<Lantern>, JsonHttpResult<DenialProblem>> Get(int id) => default!;

            [HttpGet("{id:int}/plain")]
            public Results<Ok<Lantern>, NotFound> Plain(int id) => default!;

            [HttpPost("{id:int}/open")]
            public Results<Ok<Lantern>, UnauthorizedHttpResult> Open(int id) => default!;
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
            using Microsoft.AspNetCore.Mvc.Authorization;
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

    /// <summary>How a client tells the forms of an arm apart; null for an arm it does not split.</summary>
    private static string? Forms(ExtractionResult result, string resource, string operation, int status)
        => Operation(result, resource, operation).Responses.Single(r => r.StatusCode == status).Forms is { } forms
            ? string.Join(" ", forms.Select(f => $"{((NamedTypeRef)f.Type).Target.Value.Split('.')[^1]}:{f.Test?.GetType().Name ?? "default"}"))
            : null;

    private static IEnumerable<string> Merged(ExtractionResult result)
        => result.Diagnostics.Where(d => d.Code == "SW2004").Select(d => d.Subject).Order(StringComparer.Ordinal);

    private const string Split = "ProblemDetails:ProblemContentTypeTest DenialProblem:MemberTest";

    [Fact]
    public void The_Middleware_s_Empty_401_Gets_The_ProblemDetails_Next_To_The_Annotated_Body()
    {
        var result = Extract(ProblemDetailsPages);

        Assert.Equal("ProblemDetails|DenialProblem?", Arm(result, "Vault", "Get", 401));
        Assert.Equal(Split, Forms(result, "Vault", "Get", 401));
        Assert.DoesNotContain("Vault.Get", Merged(result));
    }

    [Fact]
    public void The_Middleware_s_Empty_403_Of_A_Policy_Gets_It_Too()
    {
        var result = Extract(ProblemDetailsPages);

        Assert.Equal("ProblemDetails|DenialProblem?", Arm(result, "Vault", "Guard", 403));
        Assert.Equal(Split, Forms(result, "Vault", "Guard", 403));
        // Nothing types the 401 of the same operation: the derived arm, as before.
        Assert.Equal("ProblemDetails?", Arm(result, "Vault", "Guard", 401));
    }

    [Fact]
    public void A_Controller_Annotation_An_Api_Convention_And_A_Result_Type_Of_The_Backend_Are_Read_Alike()
    {
        var result = Extract(ProblemDetailsPages);

        foreach (var (resource, operation) in new[] { ("Shelf", "Get"), ("Cellar", "FindLantern"), ("Vault", "Pass") })
        {
            Assert.Equal("ProblemDetails|DenialProblem?", Arm(result, resource, operation, 401));
            Assert.Equal(Split, Forms(result, resource, operation, 401));
        }
    }

    [Fact]
    public void A_Body_Derived_From_ProblemDetails_Or_Declared_As_Problem_Json_Is_Not_Told_Apart_And_Warns()
    {
        var result = Extract(ProblemDetailsPages);

        Assert.Equal("ProblemDetails|RefusalProblem?", Arm(result, "Vault", "Refuse", 401));
        Assert.Null(Forms(result, "Vault", "Refuse", 401));
        Assert.Equal("ProblemDetails|DenialProblem?", Arm(result, "Vault", "Seal", 401));
        Assert.Null(Forms(result, "Vault", "Seal", 401));
        Assert.Contains("Vault.Refuse", Merged(result));
        Assert.Contains("Vault.Seal", Merged(result));
    }

    [Fact]
    public void App_Wide_Authorization_Is_Read_As_Authorize()
    {
        var result = Extract(ProblemDetailsPages + " " + FallbackPolicy);

        Assert.Equal("ProblemDetails|DenialProblem?", Arm(result, "Ledger", "Get", 401));
        Assert.Equal(Split, Forms(result, "Ledger", "Get", 401));
        Assert.Equal("ProblemDetails?", Arm(result, "Ledger", "Plain", 401));
    }

    [Fact]
    public void What_Has_No_Typed_Body_Next_To_The_Middleware_s_Answer_Stays_As_It_Was()
    {
        var result = Extract(ProblemDetailsPages);

        Assert.Equal("ProblemDetails?", Arm(result, "Vault", "Plain", 401));
        // The action's own empty answer next to the annotated body: #334, unchanged.
        Assert.Equal("ProblemDetails|DenialProblem?", Arm(result, "Vault", "Open", 401));
        Assert.Equal(Split, Forms(result, "Vault", "Open", 401));
        // Anonymous: no derived arm, the annotated body alone.
        Assert.Equal("DenialProblem", Arm(result, "Vault", "Free", 401));
        Assert.Null(Operation(result, "Vault", "Free").Authorization);
        // The any-type: nothing to add, nothing to warn.
        Assert.Equal("object?", Arm(result, "Vault", "Any", 401));
        Assert.DoesNotContain("Vault.Any", Merged(result));
        // Without a fallback policy the ledger is anonymous.
        Assert.Equal("DenialProblem", Arm(result, "Ledger", "Get", 401));
    }

    [Fact]
    public void A_Derived_Arm_A_Global_Declaration_Types_Stays_As_Declared()
    {
        // The declaration says the middleware writes its body (ADR 0032, section 5): the
        // derived arm is that body, with status code pages or without, as before.
        const string global = "responses:\n  global:\n    - type: Kiosk.DenialProblem\n      statuses: [401]\n";
        foreach (var setup in new[] { ProblemDetailsPages, "" })
        {
            var result = Extract(setup + " " + FallbackPolicy, global);

            foreach (var (resource, operation) in new[] { ("Vault", "Get"), ("Vault", "Plain"), ("Vault", "Open"), ("Ledger", "Get"), ("Ledger", "Plain"), ("Ledger", "Open") })
                Assert.Equal("DenialProblem", Arm(result, resource, operation, 401));
            Assert.Equal("RefusalProblem|DenialProblem", Arm(result, "Vault", "Refuse", 401));
        }
    }

    /// <summary>
    /// The other ways authorization derives a 401 or 403, and the other places the body may be
    /// annotated: each derived arm next to a body of the action has both bodies, a client tells
    /// them apart by the content type.
    /// </summary>
    [Theory]
    [InlineData("Rack", "Roles", 403)] // [Authorize(Roles = …)]
    [InlineData("Rack", "Schemes", 401)] // [Authorize(AuthenticationSchemes = …)]: 401 only
    [InlineData("Annex", "Get", 401)] // [Authorize] on a base controller
    [InlineData("Hall", "Get", 403)] // the policy on the action, the body annotated on the controller
    [InlineData("Rack", "Challenge", 401)] // a ChallengeHttpResult of the action is a navigation, no arm
    [InlineData("Rack", "Validate", 401)] // next to the 400 of model validation
    public void Every_Derived_Arm_Next_To_A_Body_Of_The_Action_Is_Split(string resource, string operation, int status)
    {
        var result = Extract(ProblemDetailsPages);

        Assert.Equal("ProblemDetails|DenialProblem?", Arm(result, resource, operation, status));
        Assert.Equal(Split, Forms(result, resource, operation, status));
    }

    [Fact]
    public void What_Authorization_Does_Not_Derive_Stays_As_It_Was()
    {
        var result = Extract(ProblemDetailsPages);

        // Only schemes, or a plain [Authorize]: no 403 is derived, the annotated one is the action's alone.
        Assert.Equal("DenialProblem", Arm(result, "Rack", "Schemes", 403));
        Assert.Equal("DenialProblem", Arm(result, "Rack", "Lone", 403));
        // The 401 next to a policy's annotated 403: the derived arm, as before.
        Assert.Equal("ProblemDetails?", Arm(result, "Rack", "Roles", 401));
        Assert.Equal("ProblemDetails?", Arm(result, "Hall", "Get", 401));
        // The 400 of model validation next to the split 401, as without the pages.
        Assert.Equal("ValidationProblemDetails", Arm(result, "Rack", "Validate", 400));
        Assert.Equal("ValidationProblemDetails", Arm(Extract(""), "Rack", "Validate", 400));
    }

    /// <summary>
    /// <c>MapControllers().RequireAuthorization(…)</c>, a global <c>AuthorizeFilter</c>, and a
    /// fallback policy that cannot be read (<c>SW2009</c>, a policy of unknown content): both
    /// derived arms, each next to the action's annotated body.
    /// </summary>
    [Theory]
    [InlineData("app.MapControllers().RequireAuthorization(\"staff\");")]
    [InlineData("services.AddControllers(o => o.Filters.Add(new AuthorizeFilter(\"staff\")));")]
    [InlineData("var policy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build(); services.AddAuthorization(o => o.FallbackPolicy = policy);")]
    public void App_Wide_Authorization_Splits_Both_Arms(string setup)
    {
        var result = Extract(ProblemDetailsPages + " " + setup);

        Assert.Equal("ProblemDetails|DenialProblem?", Arm(result, "Ledger", "Both", 401));
        Assert.Equal(Split, Forms(result, "Ledger", "Both", 401));
        Assert.Equal("ProblemDetails|DenialProblem?", Arm(result, "Ledger", "Both", 403));
        Assert.Equal(Split, Forms(result, "Ledger", "Both", 403));
    }

    /// <summary>
    /// A global filter that declares 401 and 403 without a body (<c>typeof(void)</c>), or 401 with
    /// one: the status stays as declared, with the pages or without, as before (ADR 0032, section 7).
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_Global_Filter_Of_The_Status_Keeps_The_Arm_As_Declared(bool pages)
    {
        var prefix = pages ? ProblemDetailsPages + " " : "";

        var none = Extract(prefix + "services.AddControllers(o => { o.Filters.Add(new ProducesResponseTypeAttribute(typeof(void), 401)); o.Filters.Add(new ProducesResponseTypeAttribute(typeof(void), 403)); });");
        Assert.Equal("DenialProblem?", Arm(none, "Vault", "Get", 401));
        Assert.Equal("DenialProblem?", Arm(none, "Vault", "Guard", 403));
        Assert.Equal("", Arm(none, "Vault", "Plain", 401));
        Assert.Equal("", Arm(none, "Vault", "Guard", 401));

        var body = Extract(prefix + "services.AddControllers(o => o.Filters.Add(new ProducesResponseTypeAttribute<DenialProblem>(401)));");
        foreach (var operation in new[] { "Get", "Plain", "Open", "Guard" })
            Assert.Equal("DenialProblem", Arm(body, "Vault", operation, 401));
    }

    [Theory]
    [InlineData("services.AddProblemDetails();")]
    [InlineData("app.UseStatusCodePages();")]
    [InlineData("")]
    public void Without_Status_Code_Pages_That_Write_ProblemDetails_The_Arm_Is_The_Typed_Body_Optional(string setup)
    {
        var result = Extract(setup + " " + FallbackPolicy);

        foreach (var (resource, operation) in new[] { ("Vault", "Get"), ("Vault", "Seal"), ("Shelf", "Get"), ("Cellar", "FindLantern"), ("Vault", "Pass"), ("Vault", "Open"), ("Ledger", "Get") })
            Assert.Equal("DenialProblem?", Arm(result, resource, operation, 401));
        Assert.Equal("RefusalProblem?", Arm(result, "Vault", "Refuse", 401));
        Assert.Equal("DenialProblem?", Arm(result, "Vault", "Guard", 403));
        Assert.Equal("", Arm(result, "Vault", "Plain", 401));
        Assert.Empty(Merged(result));
    }
}
