using System.Text.Json.Nodes;
using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #352, the premise: which ways of answering a <c>ProblemDetails</c> subclass of the backend's
/// own arrive with the subclass's members (a polymorphic one with its discriminator), and the
/// framework's validation problems with their errors, in a hosted backend without <c>AddProblemDetails()</c>,
/// with it after <c>AddControllers()</c> and as if before. Asked without an <c>Accept</c> header
/// (HttpClient) and with <c>Accept: */*</c> (fetch); a line has both answers where they differ.
/// </summary>
public sealed class ProblemSubclassMembersTests
{
    private const string Source = """
        using System.Linq;
        using System.Text.Json.Serialization;
        using Microsoft.AspNetCore.Builder;
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Http.HttpResults;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.Extensions.DependencyInjection;

        namespace Kiosk;

        public sealed record Lantern(int Id, string Name);

        public sealed class FlavorProblem : ProblemDetails
        {
            public required string Flavor { get; init; }
            public int? Heat { get; init; }
        }

        public sealed class DimProblem : HttpValidationProblemDetails
        {
            public string Shade { get; init; } = "dim";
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

        public static class Make
        {
            public static FlavorProblem Problem()
            {
                var problem = new FlavorProblem { Flavor = "sour", Heat = 3, Status = 409, Title = "Flavor clash" };
                problem.Extensions["kioskId"] = "k-7";
                return problem;
            }
        }

        public static class KioskSetup
        {
            // AddProblemDetails() in a helper of the backend's own.
            public static IServiceCollection AddKioskProblems(this IServiceCollection services) => services.AddProblemDetails();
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
            }
        }

        [ApiController, Route("kiosk")]
        public sealed class KioskController : ControllerBase
        {
            [HttpGet("typed")]
            public Results<Ok<Lantern>, ProblemHttpResult> Typed() => TypedResults.Problem(Make.Problem());

            [HttpGet("direct")]
            public ProblemHttpResult Direct() => TypedResults.Problem(Make.Problem());

            [HttpGet("untyped")]
            public IResult Untyped() => Results.Problem(Make.Problem());

            [HttpGet("dim")]
            public ProblemHttpResult Dim() => TypedResults.Problem(new DimProblem { Status = 409, Errors = { ["shade"] = ["too dim"] } });

            [HttpGet("poly")]
            public ProblemHttpResult Poly() => TypedResults.Problem(new HotProblem { Taste = "x", Glow = 2, Status = 409 });

            [HttpGet("validation")]
            public ProblemHttpResult Validation() => TypedResults.Problem(new HttpValidationProblemDetails(new Dictionary<string, string[]> { ["shade"] = ["too dim"] }) { Status = 422 });

            [HttpGet("mvc-validation")]
            public ProblemHttpResult MvcValidation() => TypedResults.Problem(new ValidationProblemDetails(new Dictionary<string, string[]> { ["shade"] = ["too dim"] }) { Status = 422 });

            [HttpGet("object")]
            public IActionResult Object() => new ObjectResult(Make.Problem()) { StatusCode = 409 };

            [HttpGet("conflict")]
            public IActionResult MvcConflict() => Conflict(Make.Problem());

            [HttpGet("status")]
            public ActionResult<Lantern> Status() => StatusCode(409, Make.Problem());

            [HttpGet("typed-conflict")]
            public Results<Ok<Lantern>, Conflict<FlavorProblem>> TypedConflict() => TypedResults.Conflict(Make.Problem());

            [HttpGet("json")]
            public Results<Ok<Lantern>, JsonHttpResult<FlavorProblem>> Json() => TypedResults.Json(Make.Problem(), statusCode: 409);

            [HttpGet("extensions")]
            public ProblemHttpResult Extensions() => TypedResults.Problem("sour", statusCode: 409, extensions: new Dictionary<string, object?> { ["flavor"] = "sour", ["heat"] = 3 });

            [HttpGet("mvc-problem")]
            public IActionResult MvcProblem() => Problem("sour", statusCode: 409);
        }

        // Without [ApiController].
        [Route("plain")]
        public sealed class PlainController : ControllerBase
        {
            [HttpGet("typed")]
            public Results<Ok<Lantern>, ProblemHttpResult> Typed() => TypedResults.Problem(Make.Problem());

            [HttpGet("conflict")]
            public IActionResult MvcConflict() => Conflict(Make.Problem());
        }
        """;

    private static readonly string[] Paths =
    [
        "kiosk/typed", "kiosk/direct", "kiosk/untyped", "kiosk/dim", "kiosk/poly", "kiosk/validation", "kiosk/mvc-validation", "kiosk/object", "kiosk/conflict", "kiosk/status", "kiosk/typed-conflict", "kiosk/json",
        "kiosk/extensions", "kiosk/mvc-problem", "plain/typed", "plain/conflict",
    ];

    private static async Task<string[]> Table(string configure, string map = "", string? accept = "*/*")
    {
        await using var backend = await InlineBackend.HostAsync(Source
            .Replace("/*CONFIGURE*/", configure, StringComparison.Ordinal)
            .Replace("/*MAP*/", map, StringComparison.Ordinal));
        var lines = new List<string>();
        foreach (var path in Paths)
        {
            var answers = new List<string>();
            foreach (var header in new[] { null, accept })
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, "/" + path);
                if (header is not null)
                    request.Headers.Add("Accept", header);
                using var response = await backend.Http.SendAsync(request);
                answers.Add($"{(int)response.StatusCode} {response.Content.Headers.ContentType?.MediaType ?? "-"} {Members(await response.Content.ReadAsStringAsync())}");
            }
            lines.Add($"{path}: {string.Join(" | ", answers.Distinct())}");
        }
        return [.. lines];
    }

    /// <summary>The body's member names, sorted, with the values of the members of the subclasses and of the extension.</summary>
    private static string Members(string body)
    {
        if (body.Length == 0 || JsonNode.Parse(body) is not JsonObject json)
            return "(no object)";
        return string.Join(",", json.Select(p => p.Key).Order(StringComparer.Ordinal).Select(name => name switch
        {
            "flavor" or "heat" or "kioskId" or "shade" or "errors" or "$type" or "taste" or "glow" => $"{name}={json[name]!.ToJsonString()}",
            _ => name,
        }));
    }

    private const string Members409 = "flavor=\"sour\",heat=3,kioskId=\"k-7\"";

    [Fact]
    public async Task Without_AddProblemDetails_Every_Way_Writes_The_Members()
    {
        Assert.Equal(
            [
                $"kiosk/typed: 409 application/problem+json {Members409},status,title,type",
                $"kiosk/direct: 409 application/problem+json {Members409},status,title,type",
                $"kiosk/untyped: 409 application/problem+json {Members409},status,title,type",
                "kiosk/dim: 409 application/problem+json errors={\"shade\":[\"too dim\"]},shade=\"dim\",status,title,type",
                // A polymorphic subclass with its discriminator.
                "kiosk/poly: 409 application/problem+json $type=\"hot\",glow=2,status,taste=\"x\",title,type",
                "kiosk/validation: 422 application/problem+json errors={\"shade\":[\"too dim\"]},status,title,type",
                "kiosk/mvc-validation: 422 application/problem+json errors={\"shade\":[\"too dim\"]},status,title,type",
                $"kiosk/object: 409 application/problem+json {Members409},status,title",
                $"kiosk/conflict: 409 application/problem+json {Members409},status,title",
                $"kiosk/status: 409 application/problem+json {Members409},status,title",
                $"kiosk/typed-conflict: 409 application/json {Members409},status,title,type",
                $"kiosk/json: 409 application/json {Members409},status,title,type",
                "kiosk/extensions: 409 application/problem+json detail,flavor=\"sour\",heat=3,status,title,type",
                "kiosk/mvc-problem: 409 application/problem+json detail,status,title,traceId,type",
                $"plain/typed: 409 application/problem+json {Members409},status,title,type",
                $"plain/conflict: 409 application/problem+json {Members409},status,title",
            ],
            await Table(ProblemSubclassBackends.Without));
    }

    private static readonly string[] After =
    [
        // The problem writer: the members of the subclass are gone, extensions and traceId arrive.
        "kiosk/typed: 409 application/problem+json kioskId=\"k-7\",status,title,traceId,type",
        "kiosk/direct: 409 application/problem+json kioskId=\"k-7\",status,title,traceId,type",
        "kiosk/untyped: 409 application/problem+json kioskId=\"k-7\",status,title,traceId,type",
        // A subclass of the validation problem loses its errors as well.
        "kiosk/dim: 409 application/problem+json status,title,traceId,type",
        // A polymorphic one its discriminator, the members of every variant.
        "kiosk/poly: 409 application/problem+json status,title,traceId,type",
        // The framework's validation problems lose their errors.
        "kiosk/validation: 422 application/problem+json status,title,traceId,type",
        "kiosk/mvc-validation: 422 application/problem+json status,title,traceId,type",
        // Written as it is.
        $"kiosk/object: 409 application/problem+json {Members409},status,title",
        $"kiosk/conflict: 409 application/problem+json {Members409},status,title",
        $"kiosk/status: 409 application/problem+json {Members409},status,title",
        $"kiosk/typed-conflict: 409 application/json {Members409},status,title,type",
        $"kiosk/json: 409 application/json {Members409},status,title,type",
        "kiosk/extensions: 409 application/problem+json detail,flavor=\"sour\",heat=3,status,title,traceId,type",
        "kiosk/mvc-problem: 409 application/problem+json detail,status,title,traceId,type",
        // Without [ApiController] the problem writer writes nothing.
        "plain/typed: 409 - (no object)",
        $"plain/conflict: 409 application/problem+json {Members409},status,title",
    ];

    [Fact]
    public async Task Under_AddProblemDetails_After_AddControllers_The_Problem_Writer_Drops_The_Members()
    {
        Assert.Equal(After, await Table(ProblemSubclassBackends.After));
    }

    [Theory]
    [InlineData("services.AddKioskProblems();", "")]
    [InlineData(ProblemSubclassBackends.After, "app.UseStatusCodePages();")]
    public async Task A_Helper_And_Status_Code_Pages_Change_Nothing_Of_It(string configure, string map)
    {
        Assert.Equal(After, await Table(configure, map));
    }

    [Fact]
    public async Task Registered_Before_AddControllers_The_Members_Arrive()
    {
        var table = await Table(ProblemSubclassBackends.Before);

        foreach (var path in new[] { "kiosk/typed", "kiosk/direct", "kiosk/untyped", "plain/typed" })
            Assert.Contains(Members409, table.Single(line => line.StartsWith(path + ":", StringComparison.Ordinal)), StringComparison.Ordinal);
        Assert.Contains("errors={\"shade\":[\"too dim\"]},shade=\"dim\"", table.Single(line => line.StartsWith("kiosk/dim:", StringComparison.Ordinal)), StringComparison.Ordinal);
        foreach (var path in new[] { "kiosk/validation", "kiosk/mvc-validation" })
            Assert.Contains("errors={\"shade\":[\"too dim\"]}", table.Single(line => line.StartsWith(path + ":", StringComparison.Ordinal)), StringComparison.Ordinal);
        // The service's writer writes the variant's members, but no discriminator either.
        Assert.Equal("kiosk/poly: 409 application/problem+json glow=2,status,taste=\"x\",title,traceId,type", table.Single(line => line.StartsWith("kiosk/poly:", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Registered_Before_An_Accept_The_Default_Writer_Refuses_Gets_MVCs_Answer()
    {
        // With Accept: text/plain the service's own writer declines, and MVC's writes the plain
        // problem; neither client sends that header.
        var table = await Table(ProblemSubclassBackends.Before, accept: "text/plain");

        Assert.Equal(
            $"kiosk/typed: 409 application/problem+json {Members409},status,title,traceId,type | 409 application/problem+json kioskId=\"k-7\",status,title,traceId,type",
            table.Single(line => line.StartsWith("kiosk/typed:", StringComparison.Ordinal)));
    }
}
