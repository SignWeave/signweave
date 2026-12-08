namespace SignWeave.Tests.Backends;

/// <summary>
/// #351: an action under <c>[ApiController]</c> that returns an <c>ActionResult&lt;T&gt;</c> or
/// an <c>IActionResult</c> and answers <c>BadRequest()</c> of MVC, next to the 400 of model
/// validation. MVC's client error mapping writes it as a problem without <c>errors</c>; model
/// validation's has them. A second action answers <c>Problem(statusCode: 400)</c> under an
/// annotation of <c>ValidationProblemDetails</c>, also without <c>errors</c>.
/// </summary>
/// <remarks>Without either answer: <see cref="WithoutThem"/>.</remarks>
internal static class MvcBadRequestBackends
{
    /// <summary>Neither <c>AddProblemDetails()</c> nor status code pages.</summary>
    public const string Neither = "|";

    /// <summary>Status code pages that write ProblemDetails: both calls.</summary>
    public const string PagesWithProblemDetails = "services.AddProblemDetails();|app.UseStatusCodePages();";

    /// <summary>The client error mapping turned off: the action's 400 has no body.</summary>
    public const string MappingSuppressed = "services.Configure<ApiBehaviorOptions>(o => o.SuppressMapClientErrors = true);|";

    /// <summary>The backend with what <c>Configure</c> and <c>Map</c> add, split by <c>|</c>.</summary>
    public static string Lanterns(string setup)
    {
        var parts = setup.Split('|');
        return Source.Replace("/*CONFIGURE*/", parts[0], StringComparison.Ordinal).Replace("/*MAP*/", parts[1], StringComparison.Ordinal);
    }

    /// <summary>The backend whose actions answer neither (a 404 and a 409 instead).</summary>
    public static string WithoutThem(string setup) => Lanterns(setup)
        .Replace("return BadRequest();", "return NotFound();", StringComparison.Ordinal)
        .Replace("return Problem(statusCode: 400, title: \"Taken\");", "return Problem(statusCode: 409, title: \"Taken\");", StringComparison.Ordinal);

    private const string Source = """
        using System.Text.Json;
        using Microsoft.AspNetCore.Builder;
        using Microsoft.AspNetCore.Http;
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
            // A lantern without a title is refused by model validation; a taken one by the action.
            [HttpPost]
            public ActionResult<Lantern> Add(Lantern lantern)
            {
                if (lantern.Title == "taken")
                    return BadRequest();
                return lantern;
            }

            // The framework's validation problem declared for 400; a taken lantern is refused
            // with a problem of the action's own.
            [HttpPost("check"), ProducesResponseType<ValidationProblemDetails>(400)]
            public IActionResult Check(Lantern lantern)
            {
                if (lantern.Title == "taken")
                    return Problem(statusCode: 400, title: "Taken");
                return Ok(lantern);
            }
        }
        """;
}
