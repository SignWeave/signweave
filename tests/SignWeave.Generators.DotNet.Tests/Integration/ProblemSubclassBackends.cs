namespace SignWeave.Tests.Backends;

/// <summary>
/// #352: a controller action that hands a <c>ProblemDetails</c> subclass of the backend's own to
/// the problem writer (<c>TypedResults.Problem</c>, <c>Results.Problem</c>), next to one that
/// writes it as it is (<c>TypedResults.Conflict</c>), and one that reads it as a request body;
/// the problem writer next to a JSON body of its status, a problem whose members the server
/// demands in no particular order, and a polymorphic problem. Under <c>AddProblemDetails()</c>,
/// registered after <c>AddControllers()</c>, the problem writer's answer arrives without the
/// subclass's members and without a discriminator; registered before, and as it is, the members
/// arrive.
/// </summary>
internal static class ProblemSubclassBackends
{
    /// <summary><c>AddProblemDetails()</c> after <c>AddControllers()</c>, which the host calls first.</summary>
    public const string After = "services.AddProblemDetails();";

    /// <summary>
    /// <c>AddProblemDetails()</c> as if registered before <c>AddControllers()</c>: MVC's writer
    /// second, the order that call gives the writers (<c>ValidationProblemErrorsTests</c>).
    /// </summary>
    public const string Before = "services.AddProblemDetails(); foreach (var d in services.Where(d => d.ImplementationType?.Name == \"DefaultApiProblemDetailsWriter\").ToList()) { services.Remove(d); services.Add(d); }";

    /// <summary>Without <c>AddProblemDetails()</c>.</summary>
    public const string Without = "";

    /// <summary>The backend with what <c>Startup.Configure</c> adds.</summary>
    public static string Kiosk(string setup) => Source.Replace("/*CONFIGURE*/", setup, StringComparison.Ordinal);

    private const string Source = """
        using System.Linq;
        using System.Text.Json;
        using System.Text.Json.Serialization;
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Http.HttpResults;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.Extensions.DependencyInjection;

        namespace Kiosk;

        public sealed record Lantern(int Id, string Name);

        public class FlavorProblem : ProblemDetails
        {
            public required string Flavor { get; init; }
            public int? Heat { get; init; }
        }

        public sealed class SpicyProblem : FlavorProblem
        {
            public int Scoville { get; init; }
        }

        public sealed record Lamp(int Id, string Shade);

        // Members the server demands and members it does not, in no particular order.
        public sealed class RankProblem : ProblemDetails
        {
            public int Scoville { get; init; }
            public required string Flavor { get; init; }
            public bool Hot { get; init; }
            public required int Rank { get; init; }
        }

        [JsonPolymorphic, JsonDerivedType(typeof(PolyProblem), "base"), JsonDerivedType(typeof(HotProblem), "hot")]
        public class PolyProblem : ProblemDetails
        {
            public required string Taste { get; init; }
        }

        public sealed class HotProblem : PolyProblem
        {
            public int Glow { get; init; }
        }

        public static class Startup
        {
            public static void Configure(IServiceCollection services)
            {
                services.AddControllers().AddJsonOptions(o => o.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase);
                /*CONFIGURE*/
            }
        }

        [ApiController, Route("kiosk")]
        public sealed class KioskController : ControllerBase
        {
            private static FlavorProblem Flavor()
            {
                var problem = new FlavorProblem { Flavor = "sour", Heat = 3, Status = 409, Title = "Flavor clash" };
                problem.Extensions["kioskId"] = "k-7";
                return problem;
            }

            [HttpGet("{id:int}")]
            [ProducesResponseType<FlavorProblem>(409)]
            public Results<Ok<Lantern>, ProblemHttpResult> Get(int id)
                => id == 0 ? TypedResults.Problem(Flavor()) : TypedResults.Ok(new Lantern(id, "Lantern"));

            [HttpGet("{id:int}/spicy")]
            [ProducesResponseType<Lantern>(200)]
            [ProducesResponseType<SpicyProblem>(409)]
            public IResult Spicy(int id)
                => id == 0 ? Results.Problem(new SpicyProblem { Flavor = "hot", Heat = 9, Scoville = 5000, Status = 409 }) : Results.Ok(new Lantern(id, "Lantern"));

            // Written as it is: its members arrive in every set-up.
            [HttpGet("{id:int}/clash")]
            public Results<Ok<Lantern>, Conflict<FlavorProblem>> Clash(int id)
                => id == 0 ? TypedResults.Conflict(Flavor()) : TypedResults.Ok(new Lantern(id, "Lantern"));

            // The type as a request body: the server demands flavor.
            [HttpPost("taste")]
            public Ok<FlavorProblem> Taste(FlavorProblem problem) => TypedResults.Ok(problem);

            // The problem writer next to a body written as JSON, of one status: the content type
            // tells them apart.
            [HttpGet("{id:int}/lit")]
            [ProducesResponseType<FlavorProblem>(409), ProducesResponseType<Lamp>(409)]
            public Results<Ok<Lantern>, ProblemHttpResult, Conflict<Lamp>> Lit(int id)
                => id switch
                {
                    0 => TypedResults.Problem(Flavor()),
                    1 => TypedResults.Conflict(new Lamp(1, "red")),
                    _ => TypedResults.Ok(new Lantern(id, "Lantern")),
                };

            [HttpGet("rank")]
            [ProducesResponseType<RankProblem>(409)]
            public Results<Ok<Lantern>, ProblemHttpResult> Rank() => TypedResults.Problem(new RankProblem { Flavor = "sour", Rank = 2, Status = 409 });

            // The type as a request body: the server demands flavor and rank.
            [HttpPost("rate")]
            public Ok<RankProblem> Rate(RankProblem problem) => TypedResults.Ok(problem);

            [HttpGet("poly")]
            [ProducesResponseType<PolyProblem>(409)]
            public Results<Ok<Lantern>, ProblemHttpResult> Poly() => TypedResults.Problem(new HotProblem { Taste = "smoky", Glow = 2, Status = 409, Title = "Too hot" });
        }
        """;
}
