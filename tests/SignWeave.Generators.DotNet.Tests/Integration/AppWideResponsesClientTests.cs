using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using SignWeave.Generators.DotNet.Tests.Fixtures;
using SignWeave.Roslyn.Extraction;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #53, ADR 0032: the .NET client of a backend with a fallback policy and status code pages
/// that write ProblemDetails. Extracts an inline backend, generates the client, compiles it
/// in-process and calls it against a stub handler.
/// </summary>
public sealed class AppWideResponsesClientTests
{
    private static readonly Lazy<(Assembly Assembly, string Source)> Client = new(GenerateAndCompile);

    private static (Assembly, string) GenerateAndCompile()
    {
        var compilation = SourceCompilation.Build("""
            using Microsoft.AspNetCore.Authorization;
            using Microsoft.AspNetCore.Builder;
            using Microsoft.AspNetCore.Http.HttpResults;
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.Extensions.DependencyInjection;

            namespace MyApp;

            public sealed record Order(int Id);

            public static class Startup
            {
                public static void Configure(IServiceCollection services, WebApplication app)
                {
                    services.AddControllers();
                    services.AddProblemDetails();
                    services.AddAuthorization(o => o.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
                    app.UseStatusCodePages();
                    app.MapControllers();
                }
            }

            [ApiController, Route("orders")]
            public sealed class OrdersController : ControllerBase
            {
                [HttpGet("{id}")] public Results<Ok<Order>, NotFound> Get(int id) => default!;
                [HttpGet("open"), AllowAnonymous] public ActionResult<Order> Open() => default!;
            }
            """);
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));

        var model = SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "MyApp",
            Target = "dotnet",
        }).Model;
        var files = DotNetGenerator.Generate(model, new GeneratorOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            RootNamespace = "MyApp.Client",
            EmitBanner = false,
        });
        var assembly = GeneratedCodeCompiler.Compile(files.Where(f => f.RelativePath is "Contracts.cs" or "Rest/RestClients.cs" or "ApiResult.cs"));
        return (assembly, files.Single(f => f.RelativePath == "Rest/RestClients.cs").Contents);
    }

    private sealed class Stub(HttpResponseMessage response) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(response);
    }

    private static async Task<object> Get(HttpStatusCode status, string? contentType, string body)
    {
        var content = new ByteArrayContent(Encoding.UTF8.GetBytes(body));
        if (contentType is not null)
            content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
        var clientType = Client.Value.Assembly.GetType("MyApp.Client.Rest.OrdersClient", throwOnError: true)!;
        var http = new HttpClient(new Stub(new HttpResponseMessage(status) { Content = content })) { BaseAddress = new Uri("http://localhost/") };
        var client = Activator.CreateInstance(clientType, http, null)!;
        var task = (Task)clientType.GetMethod("GetAsync")!.Invoke(client, [1, CancellationToken.None])!;
        await task;
        return task.GetType().GetProperty("Result")!.GetValue(task)!;
    }

    [Fact]
    public void The_Result_Has_The_Derived_401_And_Every_Error_Case_Carries_An_Optional_ProblemDetails()
    {
        var source = Client.Value.Source;

        Assert.Contains("public sealed record Unauthorized(global::MyApp.Client.Contracts.ProblemDetails? Value) : OrdersGetResult(401);", source);
        Assert.Contains("public sealed record NotFound(global::MyApp.Client.Contracts.ProblemDetails? Value) : OrdersGetResult(404);", source);
        // The anonymous operation has neither arm.
        Assert.Contains("public sealed record Ok(global::MyApp.Client.Contracts.Order Value) : OrdersOpenResult(200);", source);
        Assert.DoesNotContain("OrdersOpenResult(401)", source);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "Unauthorized")]
    [InlineData(HttpStatusCode.NotFound, "NotFound")]
    public async Task An_Error_The_Status_Code_Pages_Filled_Is_Read_As_ProblemDetails(HttpStatusCode status, string expectedCase)
    {
        var result = await Get(status, "application/problem+json", $$"""{"type":"https://tools.ietf.org/html/rfc9110","title":"Nope","status":{{(int)status}}}""");

        Assert.Equal(expectedCase, result.GetType().Name);
        var problem = result.GetType().GetProperty("Value")!.GetValue(result)!;
        Assert.Equal("Nope", problem.GetType().GetProperty("Title")!.GetValue(problem));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task An_Error_That_Stayed_Empty_Has_No_Value(HttpStatusCode status)
    {
        // The middleware did not see the response (registered behind the one that answered), or
        // something in front of the backend answered.
        var result = await Get(status, null, "");

        Assert.Null(result.GetType().GetProperty("Value")!.GetValue(result));
    }
}
