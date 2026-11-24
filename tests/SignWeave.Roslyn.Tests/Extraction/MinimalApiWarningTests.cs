using SignWeave.Core.Diagnostics;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #60: minimal API endpoints (<c>MapGet</c>, <c>MapPost</c>, <c>MapGroup</c> …) are not read,
/// and a backend that has some is told so: one warning per run, with how many there are and a
/// few of their routes. Nothing is extracted from them.
/// </summary>
public sealed class MinimalApiWarningTests
{
    private static ExtractionResult Extract(string mapping, string helpers = "")
    {
        var compilation = CompilationFixture.Build($$"""
            using System;
            using Microsoft.AspNetCore.Builder;
            using Microsoft.AspNetCore.Http;
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.AspNetCore.Routing;
            using Microsoft.AspNetCore.SignalR;

            namespace Test;

            public record Note(int Id, string Text);

            public interface IPingReceiver { System.Threading.Tasks.Task Pinged(); }
            public sealed class PingHub : Hub<IPingReceiver> { }

            [ApiController, Route("api/ping")]
            public class PingController : ControllerBase
            {
                [HttpGet] public string Get() => "pong";
            }

            public static class Startup
            {
                public static void Map(WebApplication app, IEndpointRouteBuilder endpoints)
                {
                    app.MapControllers();
                    app.MapHub<PingHub>("/hubs/ping");
                    {{mapping}}
                }

                {{helpers}}
            }
            """);
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));

        return SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Test",
            Target = "typescript",
        });
    }

    private static SignWeaveDiagnostic? Warning(ExtractionResult result) => result.Diagnostics.SingleOrDefault(d => d.Code == "SW2021");

    [Fact]
    public void A_Backend_Without_Minimal_Apis_Is_Not_Warned()
    {
        Assert.Null(Warning(Extract("")));
    }

    [Theory]
    [InlineData("""app.MapGet("/healthz", () => Results.Ok());""", "GET /healthz")]
    [InlineData("""app.MapPost("/api/notes", (Note note) => TypedResults.Created($"/api/notes/{note.Id}", note));""", "POST /api/notes")]
    [InlineData("""app.MapPut("/api/notes/{id:int}", (int id, Note note) => note);""", "PUT /api/notes/{id:int}")]
    [InlineData("""app.MapDelete("api/notes/{id}", (int id) => Results.NoContent());""", "DELETE /api/notes/{id}")]
    [InlineData("""app.MapPatch("/api/notes/{id}", (int id) => Results.NoContent());""", "PATCH /api/notes/{id}")]
    [InlineData("""app.Map("/any", () => "x");""", "ANY /any")]
    [InlineData("""app.MapMethods("/opts", new[] { "OPTIONS", "HEAD" }, () => "x");""", "OPTIONS|HEAD /opts")]
    [InlineData("""endpoints.MapGet("/from-builder", () => "x");""", "GET /from-builder")]
    // A request delegate instead of a handler with parameters.
    [InlineData("""app.MapGet("/raw", (HttpContext context) => context.Response.WriteAsync("x"));""", "GET /raw")]
    // On a group: the group's prefix where it is written out.
    [InlineData("""app.MapGroup("/api/v2").MapGet("/notes/{id:int}", (int id) => new Note(id, "x"));""", "GET /api/v2/notes/{id:int}")]
    [InlineData("""var v2 = app.MapGroup("/api/v2"); v2.MapGet("notes", () => "x");""", "GET /api/v2/notes")]
    [InlineData("""var api = app.MapGroup("/api"); var v2 = api.MapGroup("v2").RequireAuthorization(); v2.MapGet("/notes", () => "x");""", "GET /api/v2/notes")]
    public void An_Endpoint_Is_Reported_With_Its_Method_And_Route(string mapping, string endpoint)
    {
        var warning = Warning(Extract(mapping));

        Assert.NotNull(warning);
        Assert.Equal("MinimalApis", warning.Subject);
        Assert.Contains("1 minimal API endpoint ", warning.Message);
        Assert.Contains($": {endpoint}.", warning.Message);
        Assert.Contains("not part of the generated client", warning.Message);
    }

    [Fact]
    public void An_Endpoint_On_A_Group_From_Elsewhere_Is_Reported_With_Its_Own_Pattern()
    {
        var warning = Warning(Extract(
            """Notes(app.MapGroup("/api"));""",
            "private static void Notes(RouteGroupBuilder group) => group.MapGet(\"/notes\", () => \"x\");"));

        Assert.NotNull(warning);
        Assert.Contains("1 minimal API endpoint ", warning.Message);
        Assert.Contains(": GET /notes.", warning.Message);
    }

    [Fact]
    public void Several_Endpoints_Are_One_Warning_With_Their_Number_And_The_First_Few()
    {
        var result = Extract("""
            app.MapGet("/a", () => "x");
            app.MapGet("/b", () => "x");
            app.MapPost("/c", () => "x");
            app.MapGet("/d", () => "x");
            app.MapGet("/e", () => "x");
            """);

        var warning = Warning(result);
        Assert.NotNull(warning);
        Assert.Contains("5 minimal API endpoints ", warning.Message);
        Assert.Contains(": GET /a, GET /b, POST /c and 2 more.", warning.Message);
    }

    [Fact]
    public void Nothing_Is_Extracted_From_A_Minimal_Api()
    {
        var result = Extract("""app.MapPost("/api/notes", (Note note) => note);""");

        Assert.Equal(["Ping"], result.Model.Rest.Select(r => r.Name));
        Assert.DoesNotContain(result.Model.Types, t => t.Name == "Note");
    }

    [Theory]
    // What maps no handler of the backend's own: controllers, hubs, the framework's endpoints.
    [InlineData("""app.MapControllerRoute("default", "{controller}/{action}");""")]
    [InlineData("""app.MapFallbackToFile("index.html");""")]
    [InlineData("""app.MapGroup("/api").MapControllers();""")]
    // A method of the backend's own with such a name.
    [InlineData("""MapGet("/x");""")]
    public void Other_Mappings_Are_No_Minimal_Api(string mapping)
    {
        Assert.Null(Warning(Extract(mapping, "private static void MapGet(string pattern) { }")));
    }
}
