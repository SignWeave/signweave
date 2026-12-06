namespace SignWeave.Tests.Backends;

/// <summary>
/// #334: an action that answers one error status in two ways, empty
/// (<c>TypedResults.Unauthorized()</c>, <c>TypedResults.NotFound()</c>) and with a body that an
/// annotation, a controller's annotation, an API convention or a result type of the backend's own
/// types. Status code pages with <c>AddProblemDetails()</c> fill the empty answer with a
/// <c>ProblemDetails</c>; the typed body arrives as it is.
/// </summary>
internal static class EmptyErrorArmBackends
{
    /// <summary>Status code pages that write ProblemDetails: both calls.</summary>
    public const string PagesWithProblemDetails = "services.AddProblemDetails();|app.UseStatusCodePages();";

    /// <summary>Status code pages alone: they write plain text.</summary>
    public const string PagesOnly = "|app.UseStatusCodePages();";

    /// <summary>The ProblemDetails service alone: nothing fills an empty answer.</summary>
    public const string ProblemDetailsOnly = "services.AddProblemDetails();|";

    /// <summary>Neither.</summary>
    public const string Neither = "|";

    /// <summary>The backend with one of the four set-ups above (what <c>Configure</c> and <c>Map</c> add, split by <c>|</c>).</summary>
    public static string Kiosk(string setup)
    {
        var parts = setup.Split('|');
        return Source.Replace("/*CONFIGURE*/", parts[0], StringComparison.Ordinal).Replace("/*MAP*/", parts[1], StringComparison.Ordinal);
    }

    private const string Source = """
        using System.Reflection;
        using System.Text.Json;
        using Microsoft.AspNetCore.Builder;
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Http.HttpResults;
        using Microsoft.AspNetCore.Http.Metadata;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.AspNetCore.Mvc.ApiExplorer;
        using Microsoft.Extensions.DependencyInjection;

        namespace Kiosk;

        public sealed record Lantern(int Id, string Name);

        // Not a ProblemDetails: every DenialProblem has its flavor.
        public sealed record DenialProblem(string Flavor, string Reason);

        // A ProblemDetails of the backend's own, with a member every one of it has.
        public sealed class RefusalProblem : ProblemDetails
        {
            public required string Flavor { get; init; }
        }

        // A result type of the backend's own that says its response (#333).
        public sealed class Denied(DenialProblem body) : IResult, IEndpointMetadataProvider
        {
            public Task ExecuteAsync(HttpContext httpContext)
            {
                httpContext.Response.StatusCode = 401;
                return httpContext.Response.WriteAsJsonAsync(body);
            }

            public static void PopulateMetadata(MethodInfo method, EndpointBuilder builder) =>
                builder.Metadata.Add(new ProducesResponseTypeMetadata(401, typeof(DenialProblem), ["application/json"]));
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

        public static class Startup
        {
            public static void Configure(IServiceCollection services)
            {
                services.AddControllers().AddJsonOptions(o => o.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase);
                /*CONFIGURE*/
            }

            public static void Map(WebApplication app)
            {
                /*MAP*/
            }
        }

        [ApiController, Route("lanterns")]
        public sealed class LanternsController : ControllerBase
        {
            internal static DenialProblem Denial() => new("sour", "No key");

            // The issue's action: the annotation names the problem content type, and the action writes it so.
            [HttpPost("{id:int}/unlock")]
            [ProducesResponseType<DenialProblem>(401, "application/problem+json")]
            public Results<Ok<Lantern>, UnauthorizedHttpResult, JsonHttpResult<DenialProblem>> Unlock(int id)
                => id switch
                {
                    0 => TypedResults.Unauthorized(),
                    1 => TypedResults.Json(Denial(), contentType: "application/problem+json", statusCode: 401),
                    _ => TypedResults.Ok(new Lantern(id, "Lantern")),
                };

            // The same, written as JSON.
            [HttpPost("{id:int}/unlock-json")]
            [ProducesResponseType<DenialProblem>(401)]
            public Results<Ok<Lantern>, UnauthorizedHttpResult, JsonHttpResult<DenialProblem>> UnlockJson(int id)
                => id switch
                {
                    0 => TypedResults.Unauthorized(),
                    1 => TypedResults.Json(Denial(), statusCode: 401),
                    _ => TypedResults.Ok(new Lantern(id, "Lantern")),
                };

            [HttpGet("{id:int}")]
            [ProducesResponseType<DenialProblem>(404)]
            public Results<Ok<Lantern>, NotFound, JsonHttpResult<DenialProblem>> Get(int id)
                => id switch
                {
                    0 => TypedResults.NotFound(),
                    1 => TypedResults.Json(Denial(), statusCode: 404),
                    _ => TypedResults.Ok(new Lantern(id, "Lantern")),
                };

            // A ProblemDetails of the backend's own next to the empty answer.
            [HttpPost("{id:int}/refuse")]
            [ProducesResponseType<RefusalProblem>(401)]
            public Results<Ok<Lantern>, UnauthorizedHttpResult, JsonHttpResult<RefusalProblem>> Refuse(int id)
                => id switch
                {
                    0 => TypedResults.Unauthorized(),
                    1 => TypedResults.Json(new RefusalProblem { Flavor = "bitter", Detail = "Refused" }, statusCode: 401),
                    _ => TypedResults.Ok(new Lantern(id, "Lantern")),
                };

            // A result type of the backend's own that says its 401.
            [HttpPost("{id:int}/pass")]
            public Results<Ok<Lantern>, UnauthorizedHttpResult, Denied> Pass(int id)
                => id switch
                {
                    0 => TypedResults.Unauthorized(),
                    1 => new Denied(Denial()),
                    _ => TypedResults.Ok(new Lantern(id, "Lantern")),
                };

            // An empty 404 alone.
            [HttpGet("{id:int}/seek")]
            public Results<Ok<Lantern>, NotFound> Seek(int id)
                => id == 0 ? TypedResults.NotFound() : TypedResults.Ok(new Lantern(id, "Lantern"));
        }

        // The annotation on the controller.
        [ApiController, Route("shelf")]
        [ProducesResponseType<DenialProblem>(404)]
        public sealed class ShelfController : ControllerBase
        {
            [HttpGet("{id:int}")]
            public Results<Ok<Lantern>, NotFound, JsonHttpResult<DenialProblem>> Get(int id)
                => id switch
                {
                    0 => TypedResults.NotFound(),
                    1 => TypedResults.Json(LanternsController.Denial(), statusCode: 404),
                    _ => TypedResults.Ok(new Lantern(id, "Lantern")),
                };
        }

        // An API convention that types the 404.
        [ApiController, Route("vault"), ApiConventionType(typeof(KioskConventions))]
        public sealed class VaultController : ControllerBase
        {
            [HttpGet("{id:int}")]
            public Results<Ok<Lantern>, NotFound, JsonHttpResult<DenialProblem>> FindLantern(int id)
                => id switch
                {
                    0 => TypedResults.NotFound(),
                    1 => TypedResults.Json(LanternsController.Denial(), statusCode: 404),
                    _ => TypedResults.Ok(new Lantern(id, "Lantern")),
                };
        }

        [ApiController, Route("ledger")]
        public sealed class LedgerController : ControllerBase
        {
            // Both answers of the status are members of the return type.
            [HttpGet("{id:int}")]
            public Results<Ok<Lantern>, NotFound, NotFound<DenialProblem>> Get(int id)
                => id switch
                {
                    0 => TypedResults.NotFound(),
                    1 => TypedResults.NotFound(LanternsController.Denial()),
                    _ => TypedResults.Ok(new Lantern(id, "Lantern")),
                };

            [HttpPost("{id:int}/check")]
            public Results<Ok<Lantern>, BadRequest, ValidationProblem> Check(int id)
                => id switch
                {
                    0 => TypedResults.BadRequest(),
                    1 => TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["name"] = ["Required"] }),
                    _ => TypedResults.Ok(new Lantern(id, "Lantern")),
                };

            // The annotation names no content type, the return statement writes problem JSON.
            [HttpPost("{id:int}/sneak")]
            [ProducesResponseType<DenialProblem>(401)]
            public Results<Ok<Lantern>, UnauthorizedHttpResult, JsonHttpResult<DenialProblem>> Sneak(int id)
                => id switch
                {
                    0 => TypedResults.Unauthorized(),
                    1 => TypedResults.Json(LanternsController.Denial(), contentType: "application/problem+json", statusCode: 401),
                    _ => TypedResults.Ok(new Lantern(id, "Lantern")),
                };
        }
        """;
}
