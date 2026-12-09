namespace SignWeave.Tests.Backends;

/// <summary>
/// #367: a controller action that model validation answers with 400 (it takes a form file) and
/// that declares a 400 of its own with the framework's validation problem, which it answers
/// through the problem writer. Under <c>AddProblemDetails()</c>, registered after
/// <c>AddControllers()</c>, the action's own 400 arrives without <c>errors</c>.
/// </summary>
internal static class ValidationProblemWriterBackends
{
    /// <summary><c>AddProblemDetails()</c> after <c>AddControllers()</c>, which the host calls first.</summary>
    public const string After = "services.AddProblemDetails();";

    /// <summary>Without <c>AddProblemDetails()</c>.</summary>
    public const string Without = "";

    /// <summary>The backend with what <c>Startup.Configure</c> adds.</summary>
    public static string Harbor(string setup) => Source.Replace("/*CONFIGURE*/", setup, StringComparison.Ordinal);

    private const string Source = """
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Http.HttpResults;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.Extensions.DependencyInjection;

        namespace Harbor;

        public sealed record Crate(int Id, string Name);

        public static class Startup
        {
            public static void Configure(IServiceCollection services)
            {
                /*CONFIGURE*/
            }
        }

        [ApiController, Route("crates")]
        public sealed class CratesController : ControllerBase
        {
            [HttpPost("upload")]
            [ProducesResponseType<HttpValidationProblemDetails>(400, "application/problem+json")]
            public Results<Created<Crate>, ProblemHttpResult> Upload(IFormFile file)
                => file.Length == 0
                    ? TypedResults.Problem(new HttpValidationProblemDetails(new Dictionary<string, string[]> { ["file"] = ["Empty."] }) { Status = 400 })
                    : TypedResults.Created("/crates/2", new Crate(2, file.FileName));
        }
        """;
}
