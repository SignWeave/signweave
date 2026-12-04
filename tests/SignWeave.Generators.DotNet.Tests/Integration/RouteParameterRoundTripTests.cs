using System.Net;
using System.Reflection;
using SignWeave.Generators.DotNet.Tests.Fixtures;
using SignWeave.Roslyn.Extraction;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #153: catch-all, optional and default-valued route placeholders. Extracts an inline backend,
/// generates the .NET client, compiles it in-process and reads the URL each call requests.
/// </summary>
public sealed class RouteParameterRoundTripTests
{
    private static readonly Lazy<Assembly> Client = new(GenerateAndCompile);

    private static Assembly GenerateAndCompile()
    {
        var compilation = SourceCompilation.Build("""
            using Microsoft.AspNetCore.Mvc;

            namespace MyApp;

            public sealed record ItemDto(int Id);

            [ApiController, Route("things")]
            public sealed class ThingsController : ControllerBase
            {
                [HttpGet("{id}")] public ActionResult<ItemDto> Get(string id) => default!;
                [HttpGet("files/{*path}")] public ActionResult<ItemDto> File(string path) => default!;
                [HttpGet("blobs/{**rest}")] public ActionResult<ItemDto> Blob(string? rest = null) => default!;
                [HttpGet("opt/{id?}")] public ActionResult<ItemDto> Optional(string? id = null) => default!;
                [HttpGet("page/{page:int?}")] public ActionResult<ItemDto> Page(int? page = null) => default!;
                [HttpGet("def/{page=1}")] public ActionResult<ItemDto> Default(int page) => default!;
                [HttpGet("search/{term?}")] public ActionResult<ItemDto> Search(int limit, string? term = null) => default!;
                [HttpGet("orders/{OrderId}")] public ActionResult<ItemDto> Order(string orderId) => default!;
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
        return GeneratedCodeCompiler.Compile(files.Where(f => f.RelativePath is "Contracts.cs" or "Rest/RestClients.cs" or "ApiResult.cs"));
    }

    private sealed class Recorder : HttpMessageHandler
    {
        public Uri? Requested { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requested = request.RequestUri;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"id":1}""", System.Text.Encoding.UTF8, "application/json"),
            });
        }
    }

    /// <summary>Calls the generated method and returns the path and query it requested.</summary>
    private static async Task<string> Request(string method, params object?[] args)
    {
        var clientType = Client.Value.GetType("MyApp.Client.Rest.ThingsClient", throwOnError: true)!;
        var recorder = new Recorder();
        var http = new HttpClient(recorder) { BaseAddress = new Uri("http://localhost/") };
        var client = Activator.CreateInstance(clientType, http, null)!;
        await (Task)clientType.GetMethod(method)!.Invoke(client, [.. args, CancellationToken.None])!;
        return recorder.Requested!.PathAndQuery;
    }

    [Fact]
    public async Task A_Plain_Parameter_Is_Encoded_As_One_Segment()
        => Assert.Equal("/things/a%20b%2Fc", await Request("GetAsync", "a b/c"));

    [Theory]
    [InlineData("readme.txt", "/things/files/readme.txt")]
    [InlineData("docs/2026/a b.txt", "/things/files/docs/2026/a%20b.txt")]
    [InlineData("docs/x?y=1#z", "/things/files/docs/x%3Fy%3D1%23z")]
    public async Task A_Catch_All_Keeps_Its_Slashes_And_Encodes_Each_Segment(string path, string expected)
        => Assert.Equal(expected, await Request("FileAsync", path));

    [Fact]
    public async Task An_Optional_Catch_All_Is_Left_Out_Without_A_Value()
    {
        Assert.Equal("/things/blobs", await Request("BlobAsync", [null]));
        Assert.Equal("/things/blobs/a/b", await Request("BlobAsync", "a/b"));
    }

    [Fact]
    public async Task An_Optional_Segment_Is_Left_Out_Without_A_Value()
    {
        Assert.Equal("/things/opt", await Request("OptionalAsync", [null]));
        Assert.Equal("/things/opt/x%20y", await Request("OptionalAsync", "x y"));
    }

    [Fact]
    public async Task An_Optional_Value_Type_Segment_Is_Left_Out_Without_A_Value()
    {
        Assert.Equal("/things/page", await Request("PageAsync", [null]));
        Assert.Equal("/things/page/3", await Request("PageAsync", 3));
    }

    [Fact]
    public async Task A_Default_Valued_Segment_Of_A_Required_Parameter_Is_Always_Sent()
        => Assert.Equal("/things/def/2", await Request("DefaultAsync", 2));

    [Fact]
    public async Task An_Optional_Path_Parameter_Follows_The_Required_Parameters()
    {
        // CS1737: optional parameters must appear after all required parameters.
        var parameters = Client.Value.GetType("MyApp.Client.Rest.ThingsClient", throwOnError: true)!
            .GetMethod("SearchAsync")!.GetParameters().Select(p => p.Name);
        Assert.Equal(["limit", "term", "ct"], parameters);

        Assert.Equal("/things/search?limit=5", await Request("SearchAsync", 5, null));
        Assert.Equal("/things/search/a%2Fb?limit=5", await Request("SearchAsync", 5, "a/b"));
    }

    [Fact]
    public async Task A_Placeholder_Matches_Its_Parameter_Whatever_The_Case()
        => Assert.Equal("/things/orders/42", await Request("OrderAsync", "42"));
}
