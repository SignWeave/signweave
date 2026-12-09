namespace SignWeave.Tests.Backends;

/// <summary>
/// #368: a backend that creates its builder itself, as a Program.cs does
/// (<c>Startup.CreateBuilder</c>, which <c>InlineBackend</c> hosts), and registers
/// <c>AddProblemDetails()</c> and <c>AddControllers()</c> as literal calls on its <c>Services</c>, in
/// either order, after the calls a Program.cs typically has before them. Its controller actions hand a
/// subclass, a validation problem and a polymorphic problem to the problem writer, and return the
/// typed validation problem.
/// </summary>
internal static class ProblemWriterOrderBackends
{
    /// <summary><c>AddProblemDetails()</c> before <c>AddControllers()</c>: the service's own writer writes.</summary>
    public const string Before = "builder.Services.AddProblemDetails(); builder.Services.AddControllers();";

    /// <summary><c>AddProblemDetails()</c> after <c>AddControllers()</c>: MVC's writer writes.</summary>
    public const string After = "builder.Services.AddControllers(); builder.Services.AddProblemDetails();";

    /// <summary>What a Program.cs typically registers before, all of the shared framework.</summary>
    public const string Typical = """
        builder.Services.AddCors(o => o.AddDefaultPolicy(p => p.WithOrigins("https://beacon.example").AllowAnyHeader()));
        builder.Services.AddAuthentication().AddCookie(o => o.LoginPath = "/login");
        builder.Services.AddAuthorization(o => o.AddPolicy("keeper", p => p.RequireRole("keeper")));
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddSignalR();
        builder.Services.Configure<BeaconOptions>(builder.Configuration.GetSection("Beacon"));
        builder.Services.AddScoped<ISignalStore, SignalStore>();
        """;

    /// <summary>The backend with the calls of <c>Startup.Configure</c>.</summary>
    public static string Beacon(string calls) => Source.Replace("/*CONFIGURE*/", calls, StringComparison.Ordinal);

    private const string Source = """
        using System.Text.Json.Serialization;
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Http.HttpResults;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.AspNetCore.Builder;
        using Microsoft.Extensions.DependencyInjection;

        namespace Beacon;

        public interface ISignalStore { }

        public sealed class SignalStore : ISignalStore { }

        public sealed class BeaconOptions { public string Name { get; set; } = ""; }

        public sealed record Signal(int Id, string Name);

        public sealed class GlareProblem : ProblemDetails
        {
            public required string Glare { get; init; }
        }

        [JsonPolymorphic, JsonDerivedType(typeof(BeamProblem), "beam"), JsonDerivedType(typeof(FlareProblem), "flare")]
        public class BeamProblem : ProblemDetails
        {
            public required string Hue { get; init; }
        }

        public sealed class FlareProblem : BeamProblem
        {
            public int Lumen { get; init; }
        }

        public static class Startup
        {
            public static WebApplicationBuilder CreateBuilder(string[] args)
            {
                var builder = WebApplication.CreateBuilder(args);
                /*CONFIGURE*/
                return builder;
            }
        }

        [ApiController, Route("signals")]
        public sealed class SignalsController : ControllerBase
        {
            [HttpGet("glare")]
            [ProducesResponseType<GlareProblem>(409, "application/problem+json")]
            public Results<Ok<Signal>, ProblemHttpResult> Glare() => TypedResults.Problem(new GlareProblem { Glare = "bright", Status = 409 });

            [HttpGet("check")]
            [ProducesResponseType<HttpValidationProblemDetails>(422, "application/problem+json")]
            public Results<Ok<Signal>, ProblemHttpResult> Check()
                => TypedResults.Problem(new HttpValidationProblemDetails(new Dictionary<string, string[]> { ["hue"] = ["Too pale."] }) { Status = 422 });

            [HttpGet("typed")]
            public Results<Ok<Signal>, ValidationProblem> Typed() => TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["hue"] = ["Too pale."] });

            [HttpGet("beam")]
            [ProducesResponseType<BeamProblem>(409, "application/problem+json")]
            public Results<Ok<Signal>, ProblemHttpResult> Beam() => TypedResults.Problem(new FlareProblem { Hue = "amber", Lumen = 7, Status = 409 });
        }
        """;
}
