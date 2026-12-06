using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #343, the premise: which ways of answering a validation problem arrive with their
/// <c>errors</c>, and what other problem results keep, in a hosted backend with and without
/// <c>AddProblemDetails()</c>. Asked without an <c>Accept</c> header (HttpClient) and with
/// <c>Accept: */*</c> (fetch); a line has both answers where they differ.
/// </summary>
public sealed class ValidationProblemErrorsTests
{
    private const string Source = """
        using System.ComponentModel.DataAnnotations;
        using System.Text.Json;
        using Microsoft.AspNetCore.Builder;
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Http.HttpResults;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.Extensions.DependencyInjection;

        namespace Lanterns;

        public sealed record Lantern(int Id, string Title);

        public sealed class OutOfOil : ProblemDetails
        {
            public int Left { get; set; }
        }

        public sealed class DimProblem : HttpValidationProblemDetails
        {
            public string Shade { get; set; } = "dim";
        }

        // A writer of the backend's own, ahead of every other: it writes the problem as what it is.
        public sealed class LanternWriter : IProblemDetailsWriter
        {
            public bool CanWrite(ProblemDetailsContext context) => true;

            public ValueTask WriteAsync(ProblemDetailsContext context)
            {
                context.HttpContext.Response.ContentType = "application/problem+json";
                return new ValueTask(context.HttpContext.Response.WriteAsync(JsonSerializer.Serialize(context.ProblemDetails, context.ProblemDetails.GetType())));
            }
        }

        public static class LanternSetup
        {
            // AddProblemDetails() in a helper of the backend's own.
            public static IServiceCollection AddLanternProblems(this IServiceCollection services) => services.AddProblemDetails();
        }

        public static class Startup
        {
            public static void Configure(IServiceCollection services)
            {
                /*CONFIGURE*/
            }

            public static void Map(WebApplication app)
            {
                /*MAP*/
                app.MapPost("/minimal/typed", () => TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["title"] = ["too long"] }));
                app.MapPost("/minimal/untyped", () => Results.ValidationProblem(new Dictionary<string, string[]> { ["title"] = ["too long"] }));
            }
        }

        [ApiController, Route("lanterns")]
        public sealed class LanternsController : ControllerBase
        {
            private static readonly Dictionary<string, string[]> Errors = new() { ["title"] = ["too long"] };

            [HttpPost("typed")]
            public Results<Ok<Lantern>, ValidationProblem> Typed() => TypedResults.ValidationProblem(Errors);

            [HttpPost("direct")]
            public ValidationProblem Direct() => TypedResults.ValidationProblem(Errors);

            [HttpPost("task")]
            public async Task<Results<Ok<Lantern>, ValidationProblem>> InTask() { await Task.Yield(); return TypedResults.ValidationProblem(Errors); }

            [HttpPost("typed-extensions")]
            public ValidationProblem TypedExtensions() => TypedResults.ValidationProblem(Errors, extensions: new Dictionary<string, object?> { ["lamp"] = "dim" });

            [HttpPost("untyped")]
            public IResult Untyped() => Results.ValidationProblem(Errors);

            [HttpPost("model-state")]
            public IActionResult FromModelState()
            {
                ModelState.AddModelError("title", "too long");
                return ValidationProblem(ModelState);
            }

            [HttpPost("automatic")]
            public int Automatic([FromQuery, Range(1, 5)] int n) => n;

            [HttpPost("bad-request")]
            public BadRequest<HttpValidationProblemDetails> BadRequestBody() => TypedResults.BadRequest(new HttpValidationProblemDetails(Errors));

            [HttpPost("subclass")]
            public BadRequest<DimProblem> Subclass() => TypedResults.BadRequest(new DimProblem { Errors = { ["title"] = ["too long"] } });

            [HttpPost("problem-extensions")]
            public ProblemHttpResult ProblemExtensions() => TypedResults.Problem("down", statusCode: 409, extensions: new Dictionary<string, object?> { ["lamp"] = "dim" });

            [HttpPost("problem-subclass")]
            public ProblemHttpResult ProblemSubclass() => TypedResults.Problem(new OutOfOil { Status = 409, Left = 0 });

            [HttpPost("mvc-problem")]
            public IActionResult MvcProblem() => Problem("down", statusCode: 409);
        }

        // Without [ApiController].
        [Route("plain")]
        public sealed class PlainController : ControllerBase
        {
            private static readonly Dictionary<string, string[]> Errors = new() { ["title"] = ["too long"] };

            [HttpPost("typed")]
            public Results<Ok<Lantern>, ValidationProblem> Typed() => TypedResults.ValidationProblem(Errors);

            [HttpPost("model-state")]
            public IActionResult FromModelState()
            {
                ModelState.AddModelError("title", "too long");
                return ValidationProblem(ModelState);
            }
        }
        """;

    private static readonly string[] Paths =
    [
        "lanterns/typed", "lanterns/direct", "lanterns/task", "lanterns/typed-extensions", "lanterns/untyped", "lanterns/model-state",
        "lanterns/automatic?n=9", "lanterns/bad-request", "lanterns/subclass", "lanterns/problem-extensions", "lanterns/problem-subclass", "lanterns/mvc-problem",
        "plain/typed", "plain/model-state", "minimal/typed", "minimal/untyped",
    ];

    private static async Task<string[]> Table(string configure, bool pages = false)
    {
        await using var backend = await InlineBackend.HostAsync(Source
            .Replace("/*CONFIGURE*/", configure, StringComparison.Ordinal)
            .Replace("/*MAP*/", pages ? "app.UseStatusCodePages();" : "", StringComparison.Ordinal));
        var lines = new List<string>();
        foreach (var path in Paths)
        {
            var answers = new List<string>();
            foreach (var accept in new[] { null, "*/*" })
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, "/" + path);
                if (accept is not null)
                    request.Headers.Add("Accept", accept);
                using var response = await backend.Http.SendAsync(request);
                answers.Add($"{(int)response.StatusCode} {response.Content.Headers.ContentType?.MediaType ?? "-"} {Members(await response.Content.ReadAsStringAsync())}");
            }
            lines.Add($"{path}: {string.Join(" | ", answers.Distinct())}");
        }
        return [.. lines];
    }

    /// <summary>The body's member names, sorted, with the value of <c>errors</c> and of an extension <c>lamp</c>.</summary>
    private static string Members(string body)
    {
        if (body.Length == 0 || JsonNode.Parse(body) is not JsonObject json)
            return "(no object)";
        return string.Join(",", json.Select(p => p.Key).Order(StringComparer.Ordinal).Select(name => name switch
        {
            "errors" or "lamp" or "left" => $"{name}={json[name]!.ToJsonString()}",
            _ => name,
        }));
    }

    private const string AddProblemDetails = "services.AddProblemDetails();";

    private static readonly string[] WithProblemDetails =
    [
        "lanterns/typed: 400 application/problem+json status,title,traceId,type",
        "lanterns/direct: 400 application/problem+json status,title,traceId,type",
        "lanterns/task: 400 application/problem+json status,title,traceId,type",
        "lanterns/typed-extensions: 400 application/problem+json lamp=\"dim\",status,title,traceId,type",
        "lanterns/untyped: 400 application/problem+json status,title,traceId,type",
        "lanterns/model-state: 400 application/problem+json errors={\"title\":[\"too long\"]},status,title,traceId,type",
        "lanterns/automatic?n=9: 400 application/problem+json errors={\"n\":[\"The field n must be between 1 and 5.\"]},status,title,traceId,type",
        "lanterns/bad-request: 400 application/json errors={\"title\":[\"too long\"]},status,title,type",
        "lanterns/subclass: 400 application/json errors={\"title\":[\"too long\"]},shade,status,title,type",
        "lanterns/problem-extensions: 409 application/problem+json detail,lamp=\"dim\",status,title,traceId,type",
        "lanterns/problem-subclass: 409 application/problem+json status,title,traceId,type",
        "lanterns/mvc-problem: 409 application/problem+json detail,status,title,traceId,type",
        // Without [ApiController] no writer takes the typed validation problem: no body at all.
        "plain/typed: 400 - (no object)",
        "plain/model-state: 400 application/problem+json errors={\"title\":[\"too long\"]},status,title,traceId,type",
        "minimal/typed: 400 application/problem+json errors={\"title\":[\"too long\"]},status,title,traceId,type",
        "minimal/untyped: 400 application/problem+json errors={\"title\":[\"too long\"]},status,title,traceId,type",
    ];

    [Fact]
    public async Task Without_AddProblemDetails_Every_Validation_Problem_Has_Its_Errors()
    {
        Assert.Equal(
            [
                "lanterns/typed: 400 application/problem+json errors={\"title\":[\"too long\"]},status,title,type",
                "lanterns/direct: 400 application/problem+json errors={\"title\":[\"too long\"]},status,title,type",
                "lanterns/task: 400 application/problem+json errors={\"title\":[\"too long\"]},status,title,type",
                "lanterns/typed-extensions: 400 application/problem+json errors={\"title\":[\"too long\"]},lamp=\"dim\",status,title,type",
                "lanterns/untyped: 400 application/problem+json errors={\"title\":[\"too long\"]},status,title,type",
                "lanterns/model-state: 400 application/problem+json errors={\"title\":[\"too long\"]},status,title,traceId,type",
                "lanterns/automatic?n=9: 400 application/problem+json errors={\"n\":[\"The field n must be between 1 and 5.\"]},status,title,traceId,type",
                "lanterns/bad-request: 400 application/json errors={\"title\":[\"too long\"]},status,title,type",
                "lanterns/subclass: 400 application/json errors={\"title\":[\"too long\"]},shade,status,title,type",
                "lanterns/problem-extensions: 409 application/problem+json detail,lamp=\"dim\",status,title,type",
                "lanterns/problem-subclass: 409 application/problem+json left=0,status,title,type",
                "lanterns/mvc-problem: 409 application/problem+json detail,status,title,traceId,type",
                "plain/typed: 400 application/problem+json errors={\"title\":[\"too long\"]},status,title,type",
                "plain/model-state: 400 application/problem+json errors={\"title\":[\"too long\"]},status,title,traceId,type",
                "minimal/typed: 400 application/problem+json errors={\"title\":[\"too long\"]},status,title,type",
                "minimal/untyped: 400 application/problem+json errors={\"title\":[\"too long\"]},status,title,type",
            ],
            await Table(""));
    }

    [Fact]
    public async Task Under_AddProblemDetails_A_Controllers_Typed_Problem_Loses_The_Members_Of_Its_Own_Type()
    {
        // The validation problem of HttpResults, typed or not, loses its errors and a problem of
        // the backend's own its members; extensions stay. MVC's validation problem, the automatic
        // 400, a typed result with a body (application/json) and minimal APIs keep them.
        Assert.Equal(WithProblemDetails, await Table(AddProblemDetails));
    }

    [Theory]
    [InlineData("services.AddLanternProblems();", false)]
    [InlineData(AddProblemDetails, true)]
    [InlineData("services.AddProblemDetails(o => o.CustomizeProblemDetails = c => c.ProblemDetails.Extensions[\"node\"] = \"a\");", false)]
    public async Task A_Helper_Status_Code_Pages_And_CustomizeProblemDetails_Change_Nothing_Of_It(string configure, bool pages)
    {
        // CustomizeProblemDetails adds its extension to every problem the service writes.
        var table = await Table(configure, pages);
        Assert.Equal(WithProblemDetails, table.Select(line => line.Replace("node,", "", StringComparison.Ordinal)));
    }

    [Theory]
    // A writer of the backend's own, registered ahead of MVC's, writes the problem as it is.
    [InlineData("services.Insert(0, ServiceDescriptor.Singleton<IProblemDetailsWriter, LanternWriter>()); services.AddProblemDetails();")]
    // The order AddProblemDetails() before AddControllers() registers the writers in (see below).
    [InlineData("services.AddProblemDetails(); foreach (var d in services.Where(d => d.ImplementationType?.Name == \"DefaultApiProblemDetailsWriter\").ToList()) { services.Remove(d); services.Add(d); }")]
    public async Task Ahead_Of_Mvcs_Writer_The_Errors_Arrive(string configure)
    {
        var table = await Table(configure);

        foreach (var path in new[] { "lanterns/typed", "lanterns/direct", "lanterns/task", "lanterns/typed-extensions", "lanterns/untyped", "plain/typed" })
            Assert.Contains("errors={\"title\":[\"too long\"]}", table.Single(line => line.StartsWith(path + ":", StringComparison.Ordinal)), StringComparison.Ordinal);
    }

    [Fact]
    public void The_Writers_Are_Registered_In_The_Order_Of_The_Calls()
    {
        static string Writers(Action<IServiceCollection> configure)
        {
            var services = new ServiceCollection();
            configure(services);
            return string.Join(", ", services.Where(d => d.ServiceType.Name == "IProblemDetailsWriter").Select(d => d.ImplementationType?.Name));
        }

        Assert.Equal("DefaultApiProblemDetailsWriter, DefaultProblemDetailsWriter", Writers(s => { s.AddControllers(); s.AddProblemDetails(); }));
        Assert.Equal("DefaultProblemDetailsWriter, DefaultApiProblemDetailsWriter", Writers(s => { s.AddProblemDetails(); s.AddControllers(); }));
    }
}
