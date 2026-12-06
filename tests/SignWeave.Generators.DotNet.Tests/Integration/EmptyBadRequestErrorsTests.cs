using System.Text.Json.Nodes;
using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #345, the premise: an action under <c>[ApiController]</c> that answers an empty 400, next to
/// the 400 of model validation, in a hosted backend. Status code pages that write ProblemDetails
/// fill the empty answer with a problem without <c>errors</c>; model validation's has them.
/// </summary>
public sealed class EmptyBadRequestErrorsTests
{
    private const string Source = """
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
            [HttpPost("typed")]
            public Results<Ok<Lantern>, BadRequest> Typed(Lantern lantern) => TypedResults.BadRequest();

            [HttpPost("mvc")]
            public IActionResult Mvc(Lantern lantern) => BadRequest();

            [HttpPost("result-class")]
            public BadRequestResult ResultClass(Lantern lantern) => new BadRequestResult();
        }

        [Route("plain")]
        public sealed class PlainController : ControllerBase
        {
            [HttpPost("typed")]
            public Results<Ok<Lantern>, BadRequest> Typed([FromBody] Lantern lantern) => TypedResults.BadRequest();
        }
        """;

    private static async Task<string[]> Table(string configure, string map)
    {
        await using var backend = await InlineBackend.HostAsync(Source
            .Replace("/*CONFIGURE*/", configure, StringComparison.Ordinal)
            .Replace("/*MAP*/", map, StringComparison.Ordinal));
        var lines = new List<string>();
        foreach (var path in new[] { "lanterns/typed", "lanterns/mvc", "lanterns/result-class", "plain/typed" })
        {
            foreach (var (name, body) in new[] { ("empty", """{"id":1,"title":"Lantern"}"""), ("invalid", """{"id":1}""") })
            {
                var answers = new List<string>();
                foreach (var accept in new[] { null, "*/*" })
                {
                    using var request = new HttpRequestMessage(HttpMethod.Post, "/" + path) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") };
                    if (accept is not null)
                        request.Headers.Add("Accept", accept);
                    using var response = await backend.Http.SendAsync(request);
                    answers.Add($"{(int)response.StatusCode} {response.Content.Headers.ContentType?.MediaType ?? "-"} {Members(await response.Content.ReadAsStringAsync())}");
                }
                lines.Add($"{path} {name}: {string.Join(" | ", answers.Distinct())}");
            }
        }
        return [.. lines];
    }

    private static string Members(string body)
    {
        if (body.Length == 0)
            return "(empty)";
        if (!body.StartsWith('{'))
            return "(text) " + body.Trim();
        if (JsonNode.Parse(body) is not JsonObject json)
            return "(no object)";
        return string.Join(",", json.Select(p => p.Key).Order(StringComparer.Ordinal).Select(name => name == "title" ? $"title={json[name]!.ToJsonString()}" : name));
    }

    private const string Validation = "400 application/problem+json errors,status,title=\"One or more validation errors occurred.\",traceId,type";
    private const string Filled = "400 application/problem+json status,title=\"Bad Request\",traceId,type";
    private const string Empty = "400 - (empty)";
    private const string Text = "400 text/plain (text) Status Code: 400; Bad Request";

    [Theory]
    [InlineData("", "", Empty, Empty)]
    [InlineData("", "app.UseStatusCodePages();", Text, Text)]
    [InlineData("services.AddProblemDetails();", "", Empty, Empty)]
    // Without [ApiController] the empty answer stays empty here, which this premise does not explain.
    [InlineData("services.AddProblemDetails();", "app.UseStatusCodePages();", Filled, Empty)]
    public async Task Only_Pages_With_ProblemDetails_Fill_The_Empty_400_And_Then_Without_Errors(string configure, string map, string typedEmpty, string plainEmpty)
    {
        Assert.Equal(
            [
                "lanterns/typed empty: " + typedEmpty,
                "lanterns/typed invalid: " + Validation,
                // MVC's client error mapping writes these in every set-up, without errors.
                "lanterns/mvc empty: " + Filled,
                "lanterns/mvc invalid: " + Validation,
                "lanterns/result-class empty: " + Filled,
                "lanterns/result-class invalid: " + Validation,
                // Without [ApiController] the action runs for an invalid request as well.
                "plain/typed empty: " + plainEmpty,
                "plain/typed invalid: " + plainEmpty,
            ],
            await Table(configure, map));
    }

    [Fact]
    public async Task With_The_Filter_Suppressed_The_Action_Answers_Every_Request()
    {
        var table = await Table(
            "services.AddProblemDetails(); services.Configure<ApiBehaviorOptions>(o => o.SuppressModelStateInvalidFilter = true);",
            "app.UseStatusCodePages();");

        Assert.Equal("lanterns/typed invalid: " + Filled, table[1]);
    }

    [Fact]
    public async Task A_Factory_Of_The_Backends_Own_Writes_What_It_Says()
    {
        var table = await Table(
            "services.AddProblemDetails(); services.Configure<ApiBehaviorOptions>(o => o.InvalidModelStateResponseFactory = c => new BadRequestObjectResult(new ValidationProblemDetails(c.ModelState)));",
            "app.UseStatusCodePages();");

        Assert.Equal("lanterns/typed empty: " + Filled, table[0]);
        Assert.Equal("lanterns/typed invalid: 400 application/problem+json errors,status,title=\"One or more validation errors occurred.\"", table[1]);
    }
}
