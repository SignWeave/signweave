using System.Text.Json.Nodes;
using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #351, the premise: an action under <c>[ApiController]</c> that returns an
/// <c>ActionResult&lt;T&gt;</c> or an <c>IActionResult</c> and answers <c>BadRequest()</c> of
/// MVC, next to the 400 of model validation, in a hosted backend. MVC's client error mapping
/// writes the empty answer as a problem without <c>errors</c>, whatever else the backend
/// registers; model validation's has them. <c>InlineBackend</c> calls <c>AddControllers()</c>
/// first, so <c>AddProblemDetails()</c> comes after it here.
/// </summary>
public sealed class MvcBadRequestErrorsTests
{
    private const string Source = """
        using Microsoft.AspNetCore.Builder;
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.Extensions.DependencyInjection;

        namespace Lanterns;

        public sealed record Lantern(int Id, string Title);

        public sealed record Denial(string Reason);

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
            [HttpPost("value")]
            public ActionResult<Lantern> Value(Lantern lantern) => BadRequest();

            [HttpPost("untyped")]
            public IActionResult Untyped(Lantern lantern) => BadRequest();

            [HttpPost("status")]
            public IActionResult Status(Lantern lantern) => StatusCode(400);

            [HttpPost("denial")]
            public ActionResult<Lantern> Denial(Lantern lantern) => BadRequest(new Denial("taken"));

            [HttpPost("not-found")]
            public IActionResult Missing(Lantern lantern) => NotFound();

            [HttpPost("conflict")]
            public IActionResult Clash(Lantern lantern) => Conflict();

            [HttpPost("annotated"), ProducesResponseType<ValidationProblemDetails>(400)]
            public ActionResult<Lantern> Annotated(Lantern lantern) => BadRequest();

            [HttpPost("problem")]
            public IActionResult Refuse(Lantern lantern) => Problem(statusCode: 400, title: "Taken");

            [HttpPost("problem-without-status")]
            public IActionResult Fail(Lantern lantern) => Problem("taken");
        }

        [Route("plain")]
        public sealed class PlainController : ControllerBase
        {
            [HttpPost("untyped")]
            public IActionResult Untyped([FromBody] Lantern lantern) => BadRequest();
        }
        """;

    private static readonly string[] Paths = ["lanterns/value", "lanterns/untyped", "lanterns/status", "lanterns/denial", "lanterns/not-found", "lanterns/conflict", "lanterns/annotated", "lanterns/problem", "lanterns/problem-without-status", "plain/untyped"];

    private static async Task<string[]> Table(string configure, string map)
    {
        await using var backend = await InlineBackend.HostAsync(Source
            .Replace("/*CONFIGURE*/", configure, StringComparison.Ordinal)
            .Replace("/*MAP*/", map, StringComparison.Ordinal));
        var lines = new List<string>();
        foreach (var path in Paths)
        {
            var answers = new List<string>();
            foreach (var accept in new[] { null, "*/*" })
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, "/" + path) { Content = new StringContent("""{"id":1,"title":"Lantern"}""", System.Text.Encoding.UTF8, "application/json") };
                if (accept is not null)
                    request.Headers.Add("Accept", accept);
                using var response = await backend.Http.SendAsync(request);
                answers.Add($"{(int)response.StatusCode} {response.Content.Headers.ContentType?.MediaType ?? "-"} {Members(await response.Content.ReadAsStringAsync())}");
            }
            lines.Add($"{path}: {string.Join(" | ", answers.Distinct())}");
        }
        using var invalid = await backend.Http.PostAsync("/lanterns/value", new StringContent("""{"id":1}""", System.Text.Encoding.UTF8, "application/json"));
        lines.Add($"invalid: {(int)invalid.StatusCode} {invalid.Content.Headers.ContentType?.MediaType ?? "-"} {Members(await invalid.Content.ReadAsStringAsync())}");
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

    private static string Mapped(int status, string title) => $"{status} application/problem+json status,title=\"{title}\",traceId,type";

    private const string Validation = "400 application/problem+json errors,status,title=\"One or more validation errors occurred.\",traceId,type";
    private const string Empty = "400 - (empty)";
    private const string Text = "400 text/plain (text) Status Code: 400; Bad Request";

    [Theory]
    [InlineData("", "", Empty)]
    [InlineData("services.AddProblemDetails();", "", Empty)]
    [InlineData("", "app.UseStatusCodePages();", Text)]
    [InlineData("services.AddProblemDetails();", "app.UseStatusCodePages();", Empty)]
    public async Task The_Client_Error_Mapping_Writes_BadRequest_Without_Errors_In_Every_Set_Up(string configure, string map, string plain)
    {
        Assert.Equal(
            [
                "lanterns/value: " + Mapped(400, "Bad Request"),
                "lanterns/untyped: " + Mapped(400, "Bad Request"),
                "lanterns/status: " + Mapped(400, "Bad Request"),
                "lanterns/denial: 400 application/json reason",
                // Their arms are none: the code of an untyped result is not read for them.
                "lanterns/not-found: " + Mapped(404, "Not Found"),
                "lanterns/conflict: " + Mapped(409, "Conflict"),
                // An annotation changes nothing on the wire.
                "lanterns/annotated: " + Mapped(400, "Bad Request"),
                // Problem(…) writes its own problem, without errors; without a status it is a 500.
                "lanterns/problem: " + Mapped(400, "Taken"),
                "lanterns/problem-without-status: 500 application/problem+json detail,status,title=\"An error occurred while processing your request.\",traceId,type",
                // Without [ApiController] there is no client error mapping, and no validation arm.
                "plain/untyped: " + plain,
                "invalid: " + Validation,
            ],
            await Table(configure, map));
    }

    [Fact]
    public async Task A_Mapping_Of_The_Backends_Own_Changes_Title_And_Type_But_Never_Adds_Errors()
    {
        var table = await Table("""services.Configure<ApiBehaviorOptions>(o => { o.ClientErrorMapping[400].Title = "Refused"; o.ClientErrorMapping[400].Link = "urn:refused"; });""", "");

        Assert.Equal("lanterns/value: " + Mapped(400, "Refused"), table[0]);
    }

    [Theory]
    // Turned off, the action's 400 is empty, or what the pages write into it.
    [InlineData("", "", Empty)]
    [InlineData("", "app.UseStatusCodePages();", Text)]
    // AddProblemDetails() after AddControllers(): the pages leave it empty. Registered before
    // AddControllers() (measured outside InlineBackend), they fill it without errors.
    [InlineData("services.AddProblemDetails();", "app.UseStatusCodePages();", Empty)]
    public async Task With_The_Mapping_Suppressed_The_400_Is_Not_Written_By_It(string configure, string map, string value)
    {
        var table = await Table("services.Configure<ApiBehaviorOptions>(o => o.SuppressMapClientErrors = true); " + configure, map);

        Assert.Equal("lanterns/value: " + value, table[0]);
        // Problem(…) is no client error: the mapping does not write it, the action does.
        Assert.Equal("lanterns/problem: " + Mapped(400, "Taken"), table[7]);
        Assert.Equal("invalid: " + Validation, table[^1]);
    }
}
