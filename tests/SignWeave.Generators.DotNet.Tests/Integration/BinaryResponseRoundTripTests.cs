using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using SignWeave.Generators.DotNet.Tests.Fixtures;
using SignWeave.Roslyn.Extraction;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #115, ADR 0026: a file response is a FileResponse that streams the body and carries its content
/// type and file name; in a multi-status union the file arm is told apart from the JSON arms.
/// Extracts an inline backend, generates the .NET client, compiles it in-process and calls it
/// against a stub handler.
/// </summary>
public sealed class BinaryResponseRoundTripTests
{
    private static readonly Lazy<Assembly> Client = new(GenerateAndCompile);

    private static IReadOnlyList<EmittedFile> Generate(string actions)
    {
        var compilation = SourceCompilation.Build($$"""
            using Microsoft.AspNetCore.Http.HttpResults;
            using Microsoft.AspNetCore.Mvc;

            namespace MyApp;

            public sealed record ItemDto(int Id);

            [ApiController, Route("files")]
            public sealed class FilesController : ControllerBase
            {
                {{actions}}
            }
            """);
        var model = SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "MyApp",
            Target = "dotnet",
        }).Model;
        return DotNetGenerator.Generate(model, new GeneratorOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            RootNamespace = "MyApp.Client",
            EmitBanner = false,
        });
    }

    private static Assembly GenerateAndCompile()
    {
        var files = Generate("""
            [HttpGet("report")] public FileContentResult Report() => default!;
            [HttpGet("{name}")] public Results<FileContentHttpResult, NotFound<ProblemDetails>> Get(string name) => default!;
            [HttpGet("item")] public ActionResult<ItemDto> Item() => default!;
            """);
        return GeneratedCodeCompiler.Compile(files.Where(f => f.RelativePath is "Contracts.cs" or "Rest/RestClients.cs" or "FileResponse.cs" or "ApiResult.cs"));
    }

    private sealed class Stub(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(respond(request));
    }

    private static HttpResponseMessage FileAnswer(byte[] bytes, string contentType, string disposition)
    {
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        content.Headers.ContentDisposition = ContentDispositionHeaderValue.Parse(disposition);
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }

    private static async Task<object> Call(Func<HttpRequestMessage, HttpResponseMessage> respond, string method, params object[] args)
    {
        var clientType = Client.Value.GetType("MyApp.Client.Rest.FilesClient", throwOnError: true)!;
        var http = new HttpClient(new Stub(respond)) { BaseAddress = new Uri("http://localhost/") };
        var client = Activator.CreateInstance(clientType, http, null)!;
        var task = (Task)clientType.GetMethod(method)!.Invoke(client, [.. args, CancellationToken.None])!;
        await task;
        // For one arm, what EnsureSuccess() returns (#297); otherwise the result.
        return GeneratedResults.OfOneArm(GeneratedResults.ResultOf(task))!;
    }

    private static T Get<T>(object target, string property) => (T)target.GetType().GetProperty(property)!.GetValue(target)!;

    [Fact]
    public async Task A_Download_Streams_The_Body_With_Its_Content_Type_And_File_Name()
    {
        var file = await Call(_ => FileAnswer([1, 2, 3], "text/csv", "attachment; filename=\"report.csv\""), "ReportAsync");

        Assert.Equal("FileResponse", file.GetType().Name);
        Assert.Equal("text/csv", Get<string>(file, "ContentType"));
        Assert.Equal("report.csv", Get<string>(file, "FileName"));
        Assert.Equal(3L, Get<long?>(file, "Length"));
        using var copy = new MemoryStream();
        await Get<Stream>(file, "Content").CopyToAsync(copy);
        Assert.Equal([1, 2, 3], copy.ToArray());
        await ((IAsyncDisposable)file).DisposeAsync();
    }

    [Fact]
    public async Task An_Encoded_File_Name_Is_Decoded()
    {
        var file = await Call(_ => FileAnswer([1], "text/plain", "attachment; filename*=UTF-8''na%C3%AFve.txt"), "ReportAsync");

        Assert.Equal("naïve.txt", Get<string>(file, "FileName"));
        ((IDisposable)file).Dispose();
    }

    [Fact]
    public async Task A_Failed_Download_Throws()
    {
        // The call returns the Unexpected arm; EnsureSuccess() throws its ApiException (#297).
        var thrown = await Assert.ThrowsAnyAsync<HttpRequestException>(() => Call(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError), "ReportAsync"));
        Assert.Equal(500, thrown.GetType().GetProperty("Status")!.GetValue(thrown));
    }

    [Fact]
    public async Task The_File_Arm_Of_A_Union_Is_Told_Apart_From_The_Json_Arms()
    {
        var found = await Call(_ => FileAnswer([9], "image/png", "inline; filename=logo.png"), "GetAsync", "logo");
        Assert.Equal("Ok", found.GetType().Name);
        var file = Get<object>(found, "Value");
        Assert.Equal("logo.png", Get<string>(file, "FileName"));
        ((IDisposable)file).Dispose();

        var missing = await Call(
            _ => new HttpResponseMessage(HttpStatusCode.NotFound)
            {
                Content = new StringContent("""{"title":"Not Found","status":404}""", System.Text.Encoding.UTF8, "application/problem+json"),
            },
            "GetAsync", "gone");
        Assert.Equal("NotFound", missing.GetType().Name);
        Assert.Equal("Not Found", Get<string>(Get<object>(missing, "Value"), "Title"));
    }

    [Fact]
    public void Downloads_Are_Read_After_The_Headers_Only_Where_Needed()
    {
        var files = Generate("""
            [HttpGet("report")] public FileContentResult Report() => default!;
            [HttpGet("item")] public ActionResult<ItemDto> Item() => default!;
            """);
        var rest = files.Single(f => f.RelativePath == "Rest/RestClients.cs").Contents;

        Assert.Contains("_http.SendAsync(request, global::System.Net.Http.HttpCompletionOption.ResponseHeadersRead, ct)", rest);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(rest, "ResponseHeadersRead"));
    }

    [Fact]
    public void Without_Downloads_There_Is_No_FileResponse()
    {
        var files = Generate("""[HttpGet("item")] public ActionResult<ItemDto> Item() => default!;""");

        Assert.DoesNotContain(files, f => f.RelativePath == "FileResponse.cs");
    }
}
