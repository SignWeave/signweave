using System.Net;
using System.Reflection;
using SignWeave.Generators.DotNet.Tests.Fixtures;
using SignWeave.Roslyn.Extraction;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #160, ADR 0030: a path value that can never be a route value is refused before the request.
/// A value of exactly "." or ".." is resolved as a path by <c>Uri</c>, so <c>Get("..")</c>
/// would request the parent route; an empty value requests the collection route.
/// </summary>
public sealed class PathValueRefusalTests
{
    private static readonly Lazy<Assembly> Client = new(GenerateAndCompile);

    private static Assembly GenerateAndCompile()
    {
        var compilation = SourceCompilation.Build("""
            using System;
            using Microsoft.AspNetCore.Mvc;

            namespace MyApp;

            public sealed record ItemDto(int Id);

            [ApiController, Route("things")]
            public sealed class ThingsController : ControllerBase
            {
                [HttpGet("{id}")] public ActionResult<ItemDto> Get(string id) => default!;
                [HttpGet("n/{id}")] public ActionResult<ItemDto> Nullable(string? id) => default!;
                [HttpGet("g/{id}")] public ActionResult<ItemDto> ByGuid(Guid? id) => default!;
                [HttpGet("num/{n}")] public ActionResult<ItemDto> Number(int n) => default!;
                [HttpGet("link/{uri}")] public ActionResult<ItemDto> Link(Uri uri) => default!;
                [HttpGet("files/{*path}")] public ActionResult<ItemDto> File(string path) => default!;
                [HttpGet("blobs/{**rest}")] public ActionResult<ItemDto> Blob(string? rest = null) => default!;
                [HttpGet("opt/{id?}")] public ActionResult<ItemDto> Optional(string? id = null) => default!;

                // A placeholder that is only part of its segment.
                [HttpGet("v{version}/info")] public ActionResult<ItemDto> Info(string version) => default!;
                [HttpGet("dl/{name}.{ext}")] public ActionResult<ItemDto> Download(string name, string ext) => default!;
                [HttpGet("hidden/.{name}")] public ActionResult<ItemDto> Hidden(string name) => default!;

                // A segment the caller may pass no value for, but which is not the end of the path.
                [HttpGet("mid/{x?}/tail")] public ActionResult<ItemDto> Mid(string? x = null) => default!;
                [HttpGet("def/{x=1}/tail")] public ActionResult<ItemDto> Default(string? x = null) => default!;
                [HttpGet("two/{a?}/{b:guid?}")] public ActionResult<ItemDto> Two(string? a = null, Guid? b = null) => default!;
            }

            [ApiController]
            public sealed class RootController : ControllerBase
            {
                [HttpGet("{**rest}")] public ActionResult<ItemDto> Any(string rest) => default!;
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

    /// <summary>Calls the generated method; returns the path it requested, or null when it sent nothing.</summary>
    private static async Task<(string? Path, Exception? Error)> Request(string method, params object?[] args)
    {
        var (requested, error) = await Send("ThingsClient", "http://localhost/", method, args);
        return (requested?.PathAndQuery, error);
    }

    /// <summary>Calls a method of a generated client; returns what it requested, or null when it sent nothing.</summary>
    private static async Task<(Uri? Requested, Exception? Error)> Send(string clientName, string baseAddress, string method, params object?[] args)
    {
        var clientType = Client.Value.GetType("MyApp.Client.Rest." + clientName, throwOnError: true)!;
        var recorder = new Recorder();
        var http = new HttpClient(recorder) { BaseAddress = new Uri(baseAddress) };
        var client = Activator.CreateInstance(clientType, http, null)!;
        try
        {
            await (Task)clientType.GetMethod(method)!.Invoke(client, [.. args, CancellationToken.None])!;
            return (recorder.Requested, null);
        }
        catch (Exception e)
        {
            return (recorder.Requested, e);
        }
    }

    private static async Task AssertRefused(string parameter, string method, params object?[] args)
    {
        var (path, error) = await Request(method, args);

        var argument = Assert.IsType<ArgumentException>(error);
        Assert.Equal(parameter, argument.ParamName);
        Assert.Null(path); // nothing was sent
    }

    [Theory]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("")]
    public Task A_Plain_Segment_Refuses_A_Dot_Segment_And_An_Empty_Value(string id) => AssertRefused("id", "GetAsync", id);

    [Theory]
    [InlineData("...", "/things/...")]
    [InlineData(".a", "/things/.a")]
    [InlineData("a..", "/things/a..")]
    [InlineData("%2e%2e", "/things/%252e%252e")] // the caller's % is encoded, so this is not a dot segment
    [InlineData("../x", "/things/..%2Fx")]
    public async Task A_Value_That_Only_Looks_Like_A_Dot_Segment_Is_Sent(string id, string expected)
        => Assert.Equal(expected, (await Request("GetAsync", id)).Path);

    [Fact]
    public async Task A_Segment_The_Route_Needs_Refuses_Null()
    {
        await AssertRefused("id", "NullableAsync", [null]);
        await AssertRefused("id", "ByGuidAsync", [null]);
    }

    [Fact]
    public async Task A_Value_That_Cannot_Be_A_Dot_Segment_Is_Sent_As_Before()
    {
        Assert.Equal("/things/num/5", (await Request("NumberAsync", 5)).Path);
        Assert.Equal("/things/g/3f2504e0-4f89-11d3-9a0c-0305e82c3301", (await Request("ByGuidAsync", Guid.Parse("3f2504e0-4f89-11d3-9a0c-0305e82c3301"))).Path);
    }

    [Fact]
    public Task A_Uri_Is_Checked_Like_A_String() => AssertRefused("uri", "LinkAsync", new Uri("..", UriKind.Relative));

    [Theory]
    [InlineData("..")]
    [InlineData("a/../b")]
    [InlineData("./a")]
    [InlineData("a/.")]
    public Task A_Catch_All_Refuses_A_Dot_Segment_Anywhere_In_Its_Value(string path) => AssertRefused("path", "FileAsync", path);

    [Theory]
    [InlineData("a/b.txt", "/things/files/a/b.txt")]
    [InlineData("a/.b/c..", "/things/files/a/.b/c..")]
    [InlineData("", "/things/files/")] // the rest of the path may be empty
    public async Task A_Catch_All_Sends_Every_Other_Value(string path, string expected)
        => Assert.Equal(expected, (await Request("FileAsync", path)).Path);

    [Fact]
    public async Task A_Segment_That_May_Be_Left_Out_Is_Left_Out_Without_A_Value_And_Refuses_A_Dot_Segment()
    {
        Assert.Equal("/things/opt", (await Request("OptionalAsync", [null])).Path);
        Assert.Equal("/things/opt", (await Request("OptionalAsync", "")).Path);
        Assert.Equal("/things/opt/x", (await Request("OptionalAsync", "x")).Path);
        await AssertRefused("id", "OptionalAsync", "..");

        Assert.Equal("/things/blobs", (await Request("BlobAsync", [null])).Path);
        await AssertRefused("rest", "BlobAsync", "a/./b");
    }

    [Fact]
    public async Task Null_For_A_Catch_All_That_Is_Not_Nullable_Is_An_ArgumentNullException()
    {
        var (path, error) = await Request("FileAsync", [null]);

        Assert.Equal("path", Assert.IsType<ArgumentNullException>(error).ParamName);
        Assert.Null(path);
    }

    [Fact]
    public async Task A_Value_That_Is_Part_Of_A_Segment_May_Be_Dots_But_Not_Empty()
    {
        // "v.." and "...txt" are not dot segments; the server reads ".." as the value.
        Assert.Equal("/things/v../info", (await Request("InfoAsync", "..")).Path);
        Assert.Equal("/things/dl/...txt", (await Request("DownloadAsync", "..", "txt")).Path);
        Assert.Equal("/things/dl/a..", (await Request("DownloadAsync", "a", ".")).Path);
        await AssertRefused("version", "InfoAsync", "");
        await AssertRefused("name", "DownloadAsync", "", "txt");
        await AssertRefused("ext", "DownloadAsync", "a", "");
    }

    [Fact]
    public async Task A_Value_Next_To_Nothing_But_A_Dot_Is_Checked_Like_A_Whole_Segment()
    {
        // ".{name}" with "." would be the dot segment "..".
        Assert.Equal("/things/hidden/.profile", (await Request("HiddenAsync", "profile")).Path);
        await AssertRefused("name", "HiddenAsync", ".");
    }

    [Fact]
    public async Task A_Segment_That_Is_Not_The_End_Of_The_Path_Needs_A_Value()
    {
        // ASP.NET Core matches a missing optional or default-valued segment only at the end:
        // "mid/tail" is another route than "mid/{x?}/tail".
        Assert.Equal("/things/mid/a/tail", (await Request("MidAsync", "a")).Path);
        await AssertRefused("x", "MidAsync", [null]);
        await AssertRefused("x", "MidAsync", "");
        await AssertRefused("x", "MidAsync", "..");

        Assert.Equal("/things/def/2/tail", (await Request("DefaultAsync", "2")).Path);
        await AssertRefused("x", "DefaultAsync", [null]);
    }

    [Fact]
    public async Task A_Segment_Is_Left_Out_Only_Together_With_Every_Later_One()
    {
        var b = Guid.Parse("3f2504e0-4f89-11d3-9a0c-0305e82c3301");

        Assert.Equal("/things/two", (await Request("TwoAsync", null, null)).Path);
        Assert.Equal("/things/two", (await Request("TwoAsync", "", null)).Path);
        Assert.Equal("/things/two/a", (await Request("TwoAsync", "a", null)).Path);
        Assert.Equal($"/things/two/a/{b}", (await Request("TwoAsync", "a", b)).Path);
        // Without "a" the value of "b" would be read as "a".
        await AssertRefused("a", "TwoAsync", null, b);
        await AssertRefused("a", "TwoAsync", "", b);
    }

    [Theory]
    [InlineData("/x")] // would be resolved from the root of the host, past the base address's path
    [InlineData("//evil.example/x")] // would name another host
    public async Task A_Catch_All_That_Starts_The_Path_Refuses_A_Leading_Slash(string rest)
    {
        var (requested, error) = await Send("RootClient", "http://localhost/api/", "AnyAsync", rest);

        Assert.Equal("rest", Assert.IsType<ArgumentException>(error).ParamName);
        Assert.Null(requested);
    }

    [Theory]
    [InlineData("a/b", "http://localhost/api/a/b")]
    [InlineData("a//b", "http://localhost/api/a//b")]
    [InlineData("", "http://localhost/api/")]
    public async Task A_Catch_All_That_Starts_The_Path_Stays_Below_The_Base_Address(string rest, string expected)
        => Assert.Equal(expected, (await Send("RootClient", "http://localhost/api/", "AnyAsync", rest)).Requested?.AbsoluteUri);

    [Fact]
    public async Task A_Catch_All_Behind_Other_Text_May_Start_With_A_Slash()
        => Assert.Equal("/things/files//a/b", (await Request("FileAsync", "/a/b")).Path);
}