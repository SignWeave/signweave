namespace SignWeave.Tests.Backends;

/// <summary>
/// #358: a middleware that answers some requests with a 400 <c>ProblemDetails</c> without
/// <c>errors</c>, declared in <c>signweave.yaml</c> with <c>scope: answered</c>, so that only the
/// operations that answer 400 already get it: an action with a body (model validation's 400), an
/// action whose code returns <c>BadRequest()</c>, and a <c>GET</c> and a <c>DELETE</c> without
/// input that do not. The set-ups and the member
/// that tells the two problems apart are those of <see cref="ProblemPairBackends"/>.
/// </summary>
internal static class GlobalScopeBackends
{
    /// <summary>The <c>signweave.yaml</c>: the middleware's <c>ProblemDetails</c> for 400, where the status is answered.</summary>
    public const string Config = "responses:\n  global:\n    - type: Microsoft.AspNetCore.Mvc.ProblemDetails\n      statuses: [400]\n      scope: answered\n";

    /// <summary>The same entry without the key: every operation gets the arm.</summary>
    public const string Unscoped = "responses:\n  global:\n    - type: Microsoft.AspNetCore.Mvc.ProblemDetails\n      statuses: [400]\n";

    /// <summary><see cref="Config"/> with <c>responses.problemDiscriminator</c>.</summary>
    public const string ConfigWithDiscriminator = Config + "  problemDiscriminator:\n    property: $type\n    problem: problem\n    validation: [validation]\n";

    /// <summary>The backend with the set-up (<c>Configure</c> and <c>Map</c>, split by <c>|</c>), with or without the discriminator.</summary>
    public static string Kiosk(string setup, bool discriminator)
    {
        var parts = setup.Split('|');
        return Source
            .Replace("/*CONFIGURE*/", parts[0] + (discriminator ? "\n" + ProblemPairBackends.Discriminator : ""), StringComparison.Ordinal)
            .Replace("/*MAP*/", parts[1], StringComparison.Ordinal);
    }

    private const string Source = """
        using System.Linq;
        using System.Text.Json;
        using System.Text.Json.Serialization.Metadata;
        using Microsoft.AspNetCore.Builder;
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Http.HttpResults;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.Extensions.DependencyInjection;

        namespace Kiosk;

        public sealed record Beacon(int Id, string Name);

        public sealed record BeaconDraft(string Name);

        /// <summary>Writes "$type" into the framework's problems: "validation" or "problem".</summary>
        public static class ProblemKinds
        {
            public static void Write(JsonTypeInfo type)
            {
                if (type.Type != typeof(ProblemDetails) && type.Type != typeof(HttpValidationProblemDetails) && type.Type != typeof(ValidationProblemDetails))
                    return;
                var kind = type.CreateJsonPropertyInfo(typeof(string), "$type");
                kind.Get = problem => problem is HttpValidationProblemDetails ? "validation" : "problem";
                kind.Order = -100;
                type.Properties.Add(kind);
            }
        }

        public static class Startup
        {
            public static void Configure(IServiceCollection services)
            {
                // Nothing in the source declares the middleware's 400: signweave.yaml does.
                services.AddControllers().AddJsonOptions(o => o.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase);
                /*CONFIGURE*/
            }

            public static void Map(WebApplication app)
            {
                /*MAP*/
                // Beacon 0 is sealed: refused before any action runs, with a plain problem, whatever the method.
                app.Use(async (context, next) =>
                {
                    if (context.Request.Path != "/beacons/0")
                    {
                        await next(context);
                        return;
                    }
                    context.Response.StatusCode = 400;
                    var problem = new ProblemDetails { Status = 400, Title = "Beacon 0 is sealed" };
                    if (context.RequestServices.GetService<IProblemDetailsService>() is { } service)
                        await service.WriteAsync(new ProblemDetailsContext { HttpContext = context, ProblemDetails = problem });
                    else
                        await context.Response.WriteAsJsonAsync(problem);
                });
            }
        }

        [ApiController, Route("beacons")]
        public sealed class BeaconsController : ControllerBase
        {
            // A draft without a name is refused by model validation: the operation answers 400.
            [HttpPut("{id:int}")]
            public Ok<Beacon> Rename(int id, BeaconDraft draft) => TypedResults.Ok(new Beacon(id, draft.Name));

            // Nothing here answers 400.
            [HttpGet("{id:int}")]
            public Ok<Beacon> Get(int id) => TypedResults.Ok(new Beacon(id, "Lantern"));

            [HttpDelete("{id:int}")]
            public NoContent Remove(int id) => TypedResults.NoContent();

            // Answers 400 in its code, which the generator reads: the operation answers 400.
            [HttpGet("legacy/{id:int}")]
            public ActionResult<Beacon> Legacy(int id)
            {
                if (id == 0)
                    return BadRequest();
                return new Beacon(id, "Lantern");
            }
        }
        """;
}
