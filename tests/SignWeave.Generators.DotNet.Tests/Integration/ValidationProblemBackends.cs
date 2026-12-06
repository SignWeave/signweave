namespace SignWeave.Tests.Backends;

/// <summary>
/// #343: a controller action that returns <c>TypedResults.ValidationProblem</c>, next to one
/// whose request model validation refuses with MVC's <c>ValidationProblemDetails</c>. Under
/// <c>AddProblemDetails()</c> the former arrives without <c>errors</c>, the latter with them.
/// Without <c>[ApiController]</c> the former arrives without a body.
/// </summary>
internal static class ValidationProblemBackends
{
    /// <summary>The ProblemDetails service, registered after <c>AddControllers()</c>.</summary>
    public const string ProblemDetails = "services.AddProblemDetails();|";

    /// <summary>The ProblemDetails service and status code pages that write with it.</summary>
    public const string PagesWithProblemDetails = "services.AddProblemDetails();|app.UseStatusCodePages();";

    /// <summary>Without either.</summary>
    public const string Without = "|";

    /// <summary>The backend with what <c>Startup.Configure</c> and <c>Startup.Map</c> add, split by <c>|</c>.</summary>
    public static string Lanterns(string setup)
    {
        var parts = setup.Split('|');
        return Source.Replace("/*CONFIGURE*/", parts[0], StringComparison.Ordinal).Replace("/*MAP*/", parts[1], StringComparison.Ordinal);
    }

    /// <summary>
    /// A validation problem next to another body of the same status, a <c>Lamp</c>: one the action
    /// writes as its value (<c>BadRequest&lt;HttpValidationProblemDetails&gt;</c>, always with
    /// <c>errors</c>) and the typed validation problem, which sets the flag of #343 under
    /// <c>AddProblemDetails()</c>. For each, 0 answers the problem, 1 the lamp.
    /// </summary>
    public static string Lamps(string setup)
    {
        var parts = setup.Split('|');
        return LampSource.Replace("/*CONFIGURE*/", parts[0], StringComparison.Ordinal).Replace("/*MAP*/", parts[1], StringComparison.Ordinal);
    }

    private const string LampSource = """
        using System.Text.Json;
        using Microsoft.AspNetCore.Builder;
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Http.HttpResults;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.Extensions.DependencyInjection;

        namespace Lamps;

        public sealed record Lamp(int Id, string Shade);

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

        [ApiController, Route("lamps")]
        public sealed class LampsController : ControllerBase
        {
            [HttpPost("{id:int}/bad")]
            [ProducesResponseType<Lamp>(400)]
            public Results<Ok<Lamp>, BadRequest<HttpValidationProblemDetails>, JsonHttpResult<Lamp>> Bad(int id)
                => id switch
                {
                    0 => TypedResults.BadRequest(new HttpValidationProblemDetails(new Dictionary<string, string[]> { ["shade"] = ["too dark"] })),
                    1 => TypedResults.Json(new Lamp(1, "amber"), statusCode: 400),
                    _ => TypedResults.Ok(new Lamp(id, "amber")),
                };

            [HttpPost("{id:int}/check")]
            [ProducesResponseType<Lamp>(400)]
            public Results<Ok<Lamp>, ValidationProblem, JsonHttpResult<Lamp>> Check(int id)
                => id switch
                {
                    0 => TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["shade"] = ["too dark"] }),
                    1 => TypedResults.Json(new Lamp(1, "amber"), statusCode: 400),
                    _ => TypedResults.Ok(new Lamp(id, "amber")),
                };
        }
        """;

    private const string Source = """
        using System.Text.Json;
        using Microsoft.AspNetCore.Builder;
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Http.HttpResults;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.Extensions.DependencyInjection;

        namespace Lanterns;

        public sealed record Lantern(int Id, string Title);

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
            [HttpPost("{id:int}/check")]
            public Results<Ok<Lantern>, ValidationProblem> Check(int id)
                => id == 0
                    ? TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["title"] = ["too long"] })
                    : TypedResults.Ok(new Lantern(id, "Lantern"));

            // A body: model validation answers a lantern without a title with its own 400.
            [HttpPost("relight")]
            public Results<Ok<Lantern>, NotFound> Relight(Lantern lantern) => TypedResults.Ok(lantern);

            // The typed validation problem next to an empty 400 (#334): 0 answers the one, 1 the other.
            [HttpPost("{id:int}/mark")]
            public Results<Ok<Lantern>, BadRequest, ValidationProblem> Mark(int id)
                => id switch
                {
                    0 => TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["title"] = ["too long"] }),
                    1 => TypedResults.BadRequest(),
                    _ => TypedResults.Ok(new Lantern(id, "Lantern")),
                };
        }

        // Without [ApiController].
        [Route("plain")]
        public sealed class PlainController : ControllerBase
        {
            [HttpPost("{id:int}/check")]
            public Results<Ok<Lantern>, ValidationProblem> Check(int id)
                => id == 0
                    ? TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["title"] = ["too long"] })
                    : TypedResults.Ok(new Lantern(id, "Lantern"));
        }
        """;
}
