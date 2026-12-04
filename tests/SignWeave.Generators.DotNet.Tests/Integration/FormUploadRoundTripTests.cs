using System.Reflection;
using System.Text;
using SignWeave.Generators.DotNet.Tests.Fixtures;
using SignWeave.Roslyn.Extraction;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #132, ADR 0026: a form-bound action takes a generated <c>…Form</c> record (files as
/// <c>FileUpload</c>) and sends multipart/form-data with one part per form key. Extracts an inline
/// backend, generates the .NET client, compiles it in-process and inspects the request it sends.
/// </summary>
public sealed class FormUploadRoundTripTests
{
    private static readonly Lazy<Assembly> Client = new(() => GeneratedCodeCompiler.Compile(Generate().Where(f => f.RelativePath.EndsWith(".cs", StringComparison.Ordinal)
        && f.RelativePath is "Contracts.cs" or "Rest/RestClients.cs" or "ApiResult.cs" or "Forms.cs")));

    private static IReadOnlyList<EmittedFile> Generate()
    {
        var compilation = SourceCompilation.Build("""
            using System.Collections.Generic;
            using Microsoft.AspNetCore.Http;
            using Microsoft.AspNetCore.Mvc;

            namespace MyApp;

            public enum Kind { Report, Photo }
            public sealed record Document(string Title, IFormFile File, List<string>? Tags);

            [ApiController, Route("files")]
            public sealed class FilesController : ControllerBase
            {
                [HttpPost("{id}")] public ActionResult<int> Upload(string id, IFormFile file, [FromForm] string? title, [FromForm] Kind kind, List<IFormFile> attachments) => default!;
                [HttpPost("documents")] public ActionResult<int> UploadDocument([FromForm] Document document) => default!;
                [HttpPost("raw")] public ActionResult<int> UploadRaw(IFormCollection form) => default!;
            }
            """);
        var model = SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "MyApp",
            Target = "dotnet",
            // These tests are about what the client sends: the operations keep the result their action declares.
            Config = SignWeave.Tests.Shared.TestConfig.WithoutValidationArm(),
        }).Model;
        return DotNetGenerator.Generate(model, new GeneratorOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            RootNamespace = "MyApp.Client",
            EmitBanner = false,
        });
    }

    private sealed class Capture : HttpMessageHandler
    {
        public HttpRequestMessage? Request { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Request = request;
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent("7") });
        }
    }

    private static Type T(string name) => Client.Value.GetType(name, throwOnError: true)!;

    private static object Upload(string file, string fileName, string? contentType)
        => Activator.CreateInstance(T("MyApp.Client.FileUpload"), new MemoryStream(Encoding.UTF8.GetBytes(file)), fileName, contentType)!;

    private static async Task<(int Result, List<(string Name, string? FileName, string? ContentType, string Value)> Parts)> Send(string method, params object[] args)
    {
        var capture = new Capture();
        var clientType = T("MyApp.Client.Rest.FilesClient");
        var client = Activator.CreateInstance(clientType, new HttpClient(capture) { BaseAddress = new Uri("http://localhost/") }, null)!;
        var task = (Task)clientType.GetMethod(method)!.Invoke(client, [.. args, CancellationToken.None])!;
        await task;

        var content = Assert.IsType<MultipartFormDataContent>(capture.Request!.Content);
        Assert.Equal("multipart/form-data", content.Headers.ContentType?.MediaType);
        var parts = new List<(string, string?, string?, string)>();
        foreach (var part in content)
        {
            var disposition = part.Headers.ContentDisposition!;
            parts.Add((disposition.Name!.Trim('"'), disposition.FileName?.Trim('"'), part.Headers.ContentType?.MediaType, await part.ReadAsStringAsync()));
        }
        return ((int)GeneratedResults.OfOneArm(GeneratedResults.ResultOf(task))!, parts);
    }

    [Fact]
    public async Task Files_And_Values_Are_Sent_As_Named_Parts()
    {
        var kind = Enum.Parse(T("MyApp.Client.Contracts.Kind"), "Photo");
        var files = Array.CreateInstance(T("MyApp.Client.FileUpload"), 2);
        files.SetValue(Upload("one", "1.txt", null), 0);
        files.SetValue(Upload("two", "2.txt", null), 1);
        var form = Activator.CreateInstance(T("MyApp.Client.Rest.FilesUploadForm"),
            Upload("hello", "a.txt", "text/plain"), kind, "Title", files)!;

        var (result, parts) = await Send("UploadAsync", "42", form);

        Assert.Equal(7, result);
        Assert.Equal(
        [
            ("file", "a.txt", "text/plain", "hello"),
            ("title", null, "text/plain", "Title"),
            ("kind", null, "text/plain", "1"),
            ("attachments", "1.txt", null, "one"),
            ("attachments", "2.txt", null, "two"),
        ],
        parts);
    }

    [Fact]
    public async Task Optional_Values_That_Are_Not_Set_Are_Not_Sent()
    {
        var form = Activator.CreateInstance(T("MyApp.Client.Rest.FilesUploadForm"),
            Upload("hello", "a.txt", null), Enum.ToObject(T("MyApp.Client.Contracts.Kind"), 0), null, null)!;

        var (_, parts) = await Send("UploadAsync", "42", form);

        Assert.Equal(["file", "kind"], parts.Select(p => p.Name));
    }

    [Fact]
    public async Task A_Form_Dto_Is_Flattened_Into_Its_Members()
    {
        var tags = new List<string> { "a", "b" };
        var form = Activator.CreateInstance(T("MyApp.Client.Rest.FilesUploadDocumentForm"), "Report", Upload("x", "doc.pdf", "application/pdf"), tags)!;

        var (_, parts) = await Send("UploadDocumentAsync", form);

        Assert.Equal(["title", "file", "tags", "tags"], parts.Select(p => p.Name));
        Assert.Equal(["Report", "x", "a", "b"], parts.Select(p => p.Value));
    }

    [Fact]
    public async Task A_Whole_Form_Is_Sent_As_Given()
    {
        var form = new MultipartFormDataContent { { new StringContent("v"), "anything" } };

        var (_, parts) = await Send("UploadRawAsync", form);

        Assert.Equal([("anything", null, "text/plain", "v")], parts);
    }
}
