namespace SignWeave.Tests.Backends;

/// <summary>
/// #358: a backend that declares <c>ProblemDetails</c> for 400 for the whole API, because a
/// middleware answers some requests with a plain problem, next to the 400 of model validation,
/// and an action that declares the validation problem for 400 and writes one through the problem
/// writer. Nothing on the wire tells the plain problem from the validation problem, unless the
/// backend writes a member that says it: <see cref="Discriminator"/>, a contract modifier on
/// both JSON options.
/// </summary>
internal static class ProblemPairBackends
{
    /// <summary>Neither <c>AddProblemDetails()</c> nor status code pages.</summary>
    public const string Without = "|";

    /// <summary>
    /// <c>AddProblemDetails()</c> as if registered before <c>AddControllers()</c> (MVC's writer
    /// second, as in <c>ProblemSubclassBackends.Before</c>), and status code pages.
    /// </summary>
    public const string BeforeWithPages =
        "services.AddProblemDetails(); foreach (var d in services.Where(d => d.ImplementationType?.Name == \"DefaultApiProblemDetailsWriter\").ToList()) { services.Remove(d); services.Add(d); }"
        + "|app.UseStatusCodePages();";

    /// <summary>The member that says which problem a problem is, on both JSON options.</summary>
    public const string Discriminator = """
        services.PostConfigure<Microsoft.AspNetCore.Mvc.JsonOptions>(o => o.JsonSerializerOptions.TypeInfoResolver = o.JsonSerializerOptions.TypeInfoResolver!.WithAddedModifier(ProblemKinds.Write));
        services.PostConfigure<Microsoft.AspNetCore.Http.Json.JsonOptions>(o => o.SerializerOptions.TypeInfoResolver = o.SerializerOptions.TypeInfoResolver!.WithAddedModifier(ProblemKinds.Write));
        """;

    /// <summary>The <c>signweave.yaml</c> that declares <see cref="Discriminator"/>.</summary>
    public const string DiscriminatorConfig = "responses:\n  problemDiscriminator:\n    property: $type\n    problem: problem\n    validation: [validation]\n";

    /// <summary>The backend with the set-up (<c>Configure</c> and <c>Map</c>, split by <c>|</c>), with or without the discriminator.</summary>
    public static string Kiosk(string setup, bool discriminator)
    {
        var parts = setup.Split('|');
        return Source
            .Replace("/*CONFIGURE*/", parts[0] + (discriminator ? "\n" + Discriminator : ""), StringComparison.Ordinal)
            .Replace("/*MAP*/", parts[1], StringComparison.Ordinal);
    }

    private const string Source = """
        using System.Collections.Generic;
        using System.Linq;
        using System.Text.Json;
        using System.Text.Json.Serialization.Metadata;
        using Microsoft.AspNetCore.Builder;
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Http.HttpResults;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.Extensions.DependencyInjection;

        namespace Kiosk;

        public sealed record Signal(int Id, string Name);

        public sealed record SignalDraft(string Name);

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
                // A middleware answers 400 with a plain ProblemDetails: declared for the whole API.
                services.AddControllers(o => o.Filters.Add(new ProducesResponseTypeAttribute<ProblemDetails>(400)))
                    .AddJsonOptions(o => o.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase);
                /*CONFIGURE*/
            }

            public static void Map(WebApplication app)
            {
                /*MAP*/
                // Signal 0 is reserved: refused before any action runs, with a plain problem.
                app.Use(async (context, next) =>
                {
                    if (context.Request.Path != "/signals/0")
                    {
                        await next(context);
                        return;
                    }
                    context.Response.StatusCode = 400;
                    var problem = new ProblemDetails { Status = 400, Title = "Signal 0 is reserved" };
                    if (context.RequestServices.GetService<IProblemDetailsService>() is { } service)
                        await service.WriteAsync(new ProblemDetailsContext { HttpContext = context, ProblemDetails = problem });
                    else
                        await context.Response.WriteAsJsonAsync(problem);
                });
            }
        }

        [ApiController, Route("signals")]
        public sealed class SignalsController : ControllerBase
        {
            // A draft without a name is refused by model validation.
            [HttpPut("{id:int}")]
            public Ok<Signal> Rename(int id, SignalDraft draft) => TypedResults.Ok(new Signal(id, draft.Name));

            // Declares the validation problem for 400 and writes one itself for a taken name.
            [HttpPost("check"), ProducesResponseType<HttpValidationProblemDetails>(400, "application/problem+json")]
            public Results<Created<Signal>, ProblemHttpResult> Check(SignalDraft draft)
                => draft.Name == "taken"
                    ? TypedResults.Problem(new HttpValidationProblemDetails(new Dictionary<string, string[]> { ["name"] = ["taken"] }) { Status = 400 })
                    : TypedResults.Created("/signals/1", new Signal(1, draft.Name));
        }
        """;
}
