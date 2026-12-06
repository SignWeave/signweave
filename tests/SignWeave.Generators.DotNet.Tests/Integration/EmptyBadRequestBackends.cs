namespace SignWeave.Tests.Backends;

/// <summary>
/// #345: an action under <c>[ApiController]</c> that answers an empty 400, next to the 400 of
/// model validation. Status code pages that write ProblemDetails fill the empty answer with a
/// problem without <c>errors</c>; model validation's has them.
/// </summary>
internal static class EmptyBadRequestBackends
{
    /// <summary>Status code pages that write ProblemDetails: both calls.</summary>
    public const string PagesWithProblemDetails = "services.AddProblemDetails();|app.UseStatusCodePages();";

    /// <summary>Neither call.</summary>
    public const string Neither = "|";

    /// <summary>The backend with what <c>Configure</c> and <c>Map</c> add, split by <c>|</c>.</summary>
    public static string Lanterns(string setup)
    {
        var parts = setup.Split('|');
        return Source.Replace("/*CONFIGURE*/", parts[0], StringComparison.Ordinal).Replace("/*MAP*/", parts[1], StringComparison.Ordinal);
    }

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
            // A lantern without a title is refused by model validation; a dim one by the action, empty.
            [HttpPost]
            public Results<Ok<Lantern>, BadRequest> Add(Lantern lantern)
                => lantern.Title == "dim" ? TypedResults.BadRequest() : TypedResults.Ok(lantern);
        }
        """;
}
