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

    /// <summary>
    /// The backend with the calls after the creation of its builder, what <c>Startup.Map</c> adds to
    /// the pipeline, and more declarations of its own.
    /// </summary>
    public static string Beacon(string calls, string map = "", string more = "")
        => Source.Replace("/*CONFIGURE*/", calls, StringComparison.Ordinal).Replace("/*MAP*/", map, StringComparison.Ordinal).Replace("/*MORE*/", more, StringComparison.Ordinal);

    /// <summary>A middleware that writes its refusals through <c>IProblemDetailsService</c> (#382): it uses the service and registers nothing.</summary>
    public const string Refusal = """
        public sealed class RefusalMiddleware(RequestDelegate next)
        {
            public async Task InvokeAsync(HttpContext context, IProblemDetailsService problems)
            {
                if (context.Request.Headers.ContainsKey("X-Refuse"))
                {
                    context.Response.StatusCode = 400;
                    await problems.WriteAsync(new ProblemDetailsContext { HttpContext = context });
                    return;
                }
                await next(context);
            }
        }
        """;

    /// <summary>The pipeline with <see cref="Refusal"/>.</summary>
    public const string UseRefusal = "app.UseMiddleware<RefusalMiddleware>();";

    /// <summary>
    /// A writer and a problem details service of the backend's own, which write every problem with
    /// a member of their own, and a descriptor of the writer whose type its call does not show (#382).
    /// </summary>
    public const string OwnWriter = """
        public sealed class TideWriter : IProblemDetailsWriter
        {
            public bool CanWrite(ProblemDetailsContext context) => true;

            public ValueTask WriteAsync(ProblemDetailsContext context)
                => new(context.HttpContext.Response.WriteAsJsonAsync(new { writer = "tide", status = context.ProblemDetails.Status }));
        }

        public sealed class TideService : IProblemDetailsService
        {
            public ValueTask WriteAsync(ProblemDetailsContext context)
                => new(context.HttpContext.Response.WriteAsJsonAsync(new { service = "tide", status = context.ProblemDetails.Status }));
        }

        public static class TideDescriptors
        {
            public static ServiceDescriptor Writer() => ServiceDescriptor.Singleton(typeof(IProblemDetailsWriter), typeof(TideWriter));
        }
        """;

    /// <summary>
    /// #383: <c>AddProblemDetails()</c> first on the builder's <c>Services</c>, MVC later in an
    /// extension method of the backend's own, after a service of its own.
    /// </summary>
    public const string FirstThenHelper = "builder.Services.AddProblemDetails(); builder.Services.AddQuay();";

    /// <summary>The extension method of <see cref="FirstThenHelper"/>.</summary>
    public const string Quay = """
        public static class QuaySetup
        {
            public static IServiceCollection AddQuay(this IServiceCollection services)
            {
                services.AddScoped<ISignalStore, SignalStore>();
                services.AddControllers();
                return services;
            }
        }
        """;

    /// <summary>
    /// #383: <c>AddProblemDetails()</c> in an extension method of the backend's own that Program.cs
    /// calls on the builder's <c>Services</c>, with the configuration, before <c>AddControllers()</c>.
    /// </summary>
    public const string HelperFirst = "builder.Services.AddCrate(builder.Configuration); builder.Services.AddControllers();";

    /// <summary>The extension method of <see cref="HelperFirst"/>.</summary>
    public const string Crate = """
        public static class CrateSetup
        {
            public static IServiceCollection AddCrate(this IServiceCollection services, Microsoft.Extensions.Configuration.IConfiguration configuration)
            {
                services.Configure<BeaconOptions>(configuration.GetSection("Beacon"));
                services.AddProblemDetails();
                return services;
            }
        }
        """;

    /// <summary>
    /// #396: the name of the entry assembly read into a <c>bool</c>, and an <c>if</c> with an
    /// <c>else</c> that calls <see cref="KioskApi"/> in the first branch; in the second, the same
    /// helper (<paramref name="alike"/>) or MVC before <c>AddProblemDetails()</c>. The host of a
    /// test runs from an entry assembly that is no <c>Kiosk.Tool</c>: with <c>==</c> as
    /// <paramref name="compare"/> the <c>else</c> runs, with <c>!=</c> the <c>if</c>.
    /// </summary>
    public static string Branching(string compare, bool alike)
        => $"var isTool = System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name {compare} \"Kiosk.Tool\"; "
            + "if (isTool) { builder.Services.AddKioskApi(); } else { "
            + (alike ? "builder.Services.AddKioskApi(); builder.Services.AddCors(); }" : "builder.Services.AddControllers(); builder.Services.AddProblemDetails(); }");

    /// <summary>The extension method of <see cref="Branching"/>: <c>AddProblemDetails()</c>, then <c>AddControllers()</c>.</summary>
    public const string KioskApi = """
        public static class KioskApiSetup
        {
            public static IServiceCollection AddKioskApi(this IServiceCollection services)
            {
                services.AddProblemDetails();
                services.AddControllers();
                return services;
            }
        }
        """;

    private const string Source = """
        using System.Text.Json.Serialization;
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Http.HttpResults;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.AspNetCore.Builder;
        using Microsoft.Extensions.DependencyInjection;
        using Microsoft.Extensions.DependencyInjection.Extensions;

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

            public static void Map(WebApplication app)
            {
                /*MAP*/
            }
        }

        /*MORE*/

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
