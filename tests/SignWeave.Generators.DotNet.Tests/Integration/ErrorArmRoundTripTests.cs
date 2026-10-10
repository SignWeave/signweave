using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.Json;
using SignWeave.Generators.DotNet.Tests.Fixtures;
using SignWeave.Roslyn.Extraction;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #154, ADR 0027: a declared error status keeps its case when something in front of the backend
/// answers it without the declared JSON. Extracts an inline backend, generates the .NET client,
/// compiles it in-process and calls it against a stub handler.
/// </summary>
public sealed class ErrorArmRoundTripTests
{
    private static readonly Lazy<Assembly> Client = new(GenerateAndCompile);

    private static Assembly GenerateAndCompile()
    {
        var compilation = SourceCompilation.Build("""
            using Microsoft.AspNetCore.Http.HttpResults;
            using Microsoft.AspNetCore.Mvc;

            namespace MyApp;

            public sealed record ItemDto(int Id);

            [ApiController, Route("items")]
            public sealed class ItemsController : ControllerBase
            {
                [HttpGet("{id}")] public Results<Ok<ItemDto>, NotFound<ProblemDetails>, BadRequest<int>> Get(string id) => default!;
            }
            """);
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
        return GeneratedCodeCompiler.Compile(files.Where(f => f.RelativePath is "Contracts.cs" or "Rest/RestClients.cs"));
    }

    private sealed class Stub(HttpResponseMessage response) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(response);
    }

    /// <summary>A response with the body as given; <paramref name="contentType"/> null leaves the header out.</summary>
    private static HttpResponseMessage Answer(HttpStatusCode status, string? contentType, string body)
    {
        var content = new ByteArrayContent(Encoding.UTF8.GetBytes(body));
        if (contentType is not null)
            content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
        return new HttpResponseMessage(status) { Content = content };
    }

    private static async Task<object> Get(HttpResponseMessage response)
    {
        var clientType = Client.Value.GetType("MyApp.Client.Rest.ItemsClient", throwOnError: true)!;
        var http = new HttpClient(new Stub(response)) { BaseAddress = new Uri("http://localhost/") };
        var client = Activator.CreateInstance(clientType, http, null)!;
        var task = (Task)clientType.GetMethod("GetAsync")!.Invoke(client, ["42", CancellationToken.None])!;
        await task;
        return task.GetType().GetProperty("Result")!.GetValue(task)!;
    }

    private static object? Value(object result) => result.GetType().GetProperty("Value")!.GetValue(result);

    [Theory]
    [InlineData("text/plain; charset=utf-8", "404 page not found")]
    [InlineData("text/html", "<html><body>Not found</body></html>")]
    [InlineData("application/problem+json", "")]
    [InlineData("application/json", "<html>")]
    [InlineData(null, "")]
    [InlineData(null, "404 page not found")]
    public async Task A_Declared_Error_Without_The_Declared_Json_Keeps_Its_Case_And_Has_No_Value(string? contentType, string body)
    {
        var result = await Get(Answer(HttpStatusCode.NotFound, contentType, body));

        Assert.Equal("NotFound", result.GetType().Name);
        Assert.Null(Value(result));
    }

    [Theory]
    [InlineData("application/problem+json")]
    [InlineData("application/json; charset=utf-8")]
    [InlineData(null)]
    public async Task A_Declared_Error_With_Json_Is_Read(string? contentType)
    {
        var result = await Get(Answer(HttpStatusCode.NotFound, contentType, """{"title":"Gone","status":404}"""));

        Assert.Equal("NotFound", result.GetType().Name);
        var problem = Value(result)!;
        Assert.Equal("Gone", problem.GetType().GetProperty("Title")!.GetValue(problem));
    }

    [Fact]
    public async Task A_Value_Type_Error_Body_Is_Null_Without_Json_And_Read_With_It()
    {
        var plain = await Get(Answer(HttpStatusCode.BadRequest, "text/plain", "Bad Request"));
        Assert.Equal("BadRequest", plain.GetType().Name);
        Assert.Null(Value(plain));

        var json = await Get(Answer(HttpStatusCode.BadRequest, "application/json", "7"));
        Assert.Equal(7, Value(json));
    }

    [Fact]
    public async Task A_Success_Arm_Is_Read_As_Before()
    {
        // The inline backend registers no JSON options, so property names are as written.
        var ok = await Get(Answer(HttpStatusCode.OK, "application/json", """{"Id":3}"""));
        Assert.Equal("Ok", ok.GetType().Name);
        var item = Value(ok)!;
        Assert.Equal(3, item.GetType().GetProperty("Id")!.GetValue(item));

        // A 2xx response that isn't the declared JSON still throws: the value stays required.
        await Assert.ThrowsAnyAsync<JsonException>(() => Get(Answer(HttpStatusCode.OK, "text/html", "<html>")));
    }

    [Fact]
    public async Task An_Undeclared_Status_Arrives_As_Unexpected_With_Its_Text()
    {
        var result = await Get(Answer(HttpStatusCode.BadGateway, "text/html", "<html>Bad Gateway</html>"));

        Assert.Equal("Unexpected", result.GetType().Name);
        Assert.Equal(502, result.GetType().GetProperty("Status")!.GetValue(result));
        Assert.Equal("<html>Bad Gateway</html>", result.GetType().GetProperty("Body")!.GetValue(result));
    }
}
