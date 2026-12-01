using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #269, the premise of the content-type evidence: the content type every way of the framework
/// to write a <c>ProblemDetails</c> or a <c>ValidationProblemDetails</c> gives the response, and
/// what an error type of the backend's own is written with. Asked of hosted backends, without an
/// <c>Accept</c> header (HttpClient) and with <c>Accept: */*</c> (fetch).
/// </summary>
public sealed class ProblemContentTypeTests
{
    private const string Actions = """
        using System.ComponentModel.DataAnnotations;
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Http.HttpResults;
        using Microsoft.AspNetCore.Mvc;

        namespace Backend;

        public sealed record ErrorInfo(string Code);
        public class OutOfStock : ProblemDetails { public int Left { get; set; } }

        [ApiController, Route("p")]
        public class ProblemsController : ControllerBase
        {
            [HttpGet("validation")] public int Validation([Range(1, 5)] int n) => n;
            [HttpGet("mapped")] public ActionResult<int> Mapped() => NotFound();
            [HttpGet("mapped-object")] public ActionResult<int> MappedObject() => NotFound(new ErrorInfo("own"));
            [HttpGet("typed-empty")] public Results<Ok<int>, NotFound> TypedEmpty() => TypedResults.NotFound();
            [HttpGet("throws")] public int Throws() => throw new InvalidOperationException("down");
            [HttpGet("problem")] public IActionResult Problem() => base.Problem("down", statusCode: 409);
            [HttpGet("validation-problem")] public IActionResult ValidationProblem() => base.ValidationProblem(new Microsoft.AspNetCore.Mvc.ModelBinding.ModelStateDictionary());
            [HttpGet("typed-problem")] public ProblemHttpResult TypedProblem() => TypedResults.Problem("down", statusCode: 409);
            [HttpGet("typed-validation")] public ValidationProblem TypedValidation() => TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["n"] = ["bad"] });
            [HttpGet("typed-own-problem")] public BadRequest<ProblemDetails> TypedOwnProblem() => TypedResults.BadRequest(new ProblemDetails { Title = "own" });
            [HttpGet("object-problem")] public IActionResult ObjectProblem() => BadRequest(new ProblemDetails { Title = "own" });
            [HttpGet("typed-subclass")] public Conflict<OutOfStock> TypedSubclass() => TypedResults.Conflict(new OutOfStock { Left = 0 });
            [HttpGet("object-subclass")] public IActionResult ObjectSubclass() => Conflict(new OutOfStock { Left = 0 });
            [HttpGet("typed-own")] public BadRequest<ErrorInfo> TypedOwn() => TypedResults.BadRequest(new ErrorInfo("own"));
        }
        """;

    private static readonly string[] Paths =
    [
        "validation?n=9", "mapped", "mapped-object", "typed-empty", "throws", "problem", "validation-problem", "typed-problem",
        "typed-validation", "typed-own-problem", "object-problem", "typed-subclass", "object-subclass", "typed-own",
    ];

    private static string Backend(string configure, string map) => Actions + $$"""

        public static class Startup
        {
            public static void Configure(Microsoft.Extensions.DependencyInjection.IServiceCollection services)
            {
                {{configure}}
            }

            public static void Map(Microsoft.AspNetCore.Builder.WebApplication app)
            {
                {{map}}
            }
        }
        """;

    private static async Task<string[]> Table(string configure, string map)
    {
        await using var backend = await InlineBackend.HostAsync(Backend(configure, map));
        var lines = new List<string>();
        foreach (var path in Paths)
        {
            var answers = new List<string>();
            foreach (var accept in new[] { null, "*/*" })
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, "/p/" + path);
                if (accept is not null)
                    request.Headers.Add("Accept", accept);
                try
                {
                    using var response = await backend.Http.SendAsync(request);
                    answers.Add($"{(int)response.StatusCode} {response.Content.Headers.ContentType?.MediaType ?? "-"}");
                }
                catch (InvalidOperationException)
                {
                    answers.Add("throws");
                }
            }
            lines.Add($"{path}: {string.Join(" | ", answers.Distinct())}");
        }
        return [.. lines];
    }

    [Fact]
    public async Task Without_Problem_Details_Services()
    {
        Assert.Equal(
            [
                "validation?n=9: 400 application/problem+json",
                "mapped: 404 application/problem+json",
                "mapped-object: 404 application/json",
                "typed-empty: 404 -",
                "throws: throws",
                "problem: 409 application/problem+json",
                "validation-problem: 400 application/problem+json",
                "typed-problem: 409 application/problem+json",
                "typed-validation: 400 application/problem+json",
                "typed-own-problem: 400 application/json",
                "object-problem: 400 application/problem+json",
                "typed-subclass: 409 application/json",
                "object-subclass: 409 application/problem+json",
                "typed-own: 400 application/json",
            ],
            await Table("", ""));
    }

    [Fact]
    public async Task With_Problem_Details_Status_Code_Pages_And_The_Exception_Handler()
    {
        Assert.Equal(
            [
                "validation?n=9: 400 application/problem+json",
                "mapped: 404 application/problem+json",
                "mapped-object: 404 application/json",
                "typed-empty: 404 application/problem+json",
                "throws: 500 application/problem+json",
                "problem: 409 application/problem+json",
                "validation-problem: 400 application/problem+json",
                "typed-problem: 409 application/problem+json",
                "typed-validation: 400 application/problem+json",
                "typed-own-problem: 400 application/json",
                "object-problem: 400 application/problem+json",
                "typed-subclass: 409 application/json",
                "object-subclass: 409 application/problem+json",
                "typed-own: 400 application/json",
            ],
            await Table(
                "Microsoft.Extensions.DependencyInjection.ProblemDetailsServiceCollectionExtensions.AddProblemDetails(services, o => o.CustomizeProblemDetails = c => c.ProblemDetails.Extensions[\"node\"] = \"a\");",
                "Microsoft.AspNetCore.Builder.ExceptionHandlerExtensions.UseExceptionHandler(app); Microsoft.AspNetCore.Builder.StatusCodePagesExtensions.UseStatusCodePages(app);"));
    }

    [Fact]
    public async Task With_An_Invalid_Model_State_Response_Factory_Of_The_Backends_Own()
    {
        Assert.Equal(
            [
                "validation?n=9: 400 application/problem+json",
                "mapped: 404 application/problem+json",
                "mapped-object: 404 application/json",
                "typed-empty: 404 -",
                "throws: throws",
                "problem: 409 application/problem+json",
                "validation-problem: 400 application/problem+json",
                "typed-problem: 409 application/problem+json",
                "typed-validation: 400 application/problem+json",
                "typed-own-problem: 400 application/json",
                "object-problem: 400 application/problem+json",
                "typed-subclass: 409 application/json",
                "object-subclass: 409 application/problem+json",
                "typed-own: 400 application/json",
            ],
            await Table(
                "Microsoft.Extensions.DependencyInjection.OptionsServiceCollectionExtensions.Configure<ApiBehaviorOptions>(services, o => o.InvalidModelStateResponseFactory = c => new BadRequestObjectResult(new ValidationProblemDetails(c.ModelState)));",
                ""));
    }
}
