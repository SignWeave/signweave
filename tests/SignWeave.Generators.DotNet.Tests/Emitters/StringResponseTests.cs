using System.Net;
using System.Reflection;
using System.Text;
using SignWeave.Generators.DotNet.Tests.Fixtures;
using SignWeave.Roslyn.Extraction;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Emitters;

/// <summary>
/// #232: an arm whose body is a <c>string</c> is read by the response's content type: the text
/// as it is, unless the content type says it is JSON. A success arm with <c>ReadString</c>, an
/// error arm with <c>TryReadString</c>, which never throws. Every other arm is read as before.
/// The round trip against a backend is <c>TextResponseRoundTripTests</c>.
/// </summary>
public sealed class StringResponseTests
{
    private static readonly Lazy<(string Source, Assembly Assembly)> Client = new(() => Generate("""
        using System;
        using Microsoft.AspNetCore.Http.HttpResults;
        using Microsoft.AspNetCore.Mvc;

        namespace MyApp;

        public sealed record ItemDto(int Id);

        [Route("names")]
        public sealed class NamesController : ControllerBase
        {
            [HttpGet("one")] public ActionResult<string> One() => "x";
            [HttpGet("arms/{id}")] public Results<Ok<string>, Created<string>, NotFound<string>> Arms(int id) => default!;
            [HttpGet("maybe")] public Results<Ok<string>, Ok, NotFound> Maybe() => default!;
            [HttpGet("maybe-one")] public Results<Ok<string>, Ok> MaybeOne() => default!;

            // No string: parsed as JSON.
            [HttpGet("many")] public string[] Many() => [];
            [HttpGet("id")] public Guid Id() => Guid.Empty;
        }

        [Route("items")]
        public sealed class ItemsController : ControllerBase
        {
            [HttpGet] public ItemDto Item() => new(1);
        }
        """));

    private static (string Source, Assembly Assembly) Generate(string source)
    {
        var model = SymbolExtractor.ExtractFromCompilation(SourceCompilation.Build(source), new ExtractionOptions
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
        return (
            files.Single(f => f.RelativePath == "Rest/RestClients.cs").Contents,
            GeneratedCodeCompiler.Compile(files.Where(f => f.RelativePath is "Contracts.cs" or "Rest/RestClients.cs" or "ApiResult.cs" or "Internal/GlobalUsings.cs")));
    }

    [Fact]
    public void A_String_Body_Of_A_Success_Arm_Is_Read_With_ReadString()
    {
        var source = Client.Value.Source;

        // Every success arm of a result, the only one included, and an optional body when the response has text.
        Assert.Contains("200 => new NamesOneResult.Ok(ReadString(response, __body, _json, nullable: false)!),", source);
        Assert.Contains("200 => new NamesArmsResult.Ok(ReadString(response, __body, _json, nullable: false)!),", source);
        Assert.Contains("201 => new NamesArmsResult.Created(ReadString(response, __body, _json, nullable: false)!),", source);
        Assert.Contains("200 => new NamesMaybeResult.Ok(string.IsNullOrEmpty(__body) ? null : ReadString(response, __body, _json, nullable: false)!),", source);
        Assert.Contains("200 => new NamesMaybeOneResult.Ok(string.IsNullOrEmpty(__body) ? null : ReadString(response, __body, _json, nullable: false)!),", source);
    }

    [Fact]
    public void A_String_Body_Of_An_Error_Arm_Is_Read_By_Content_Type_Without_Throwing()
    {
        // ADR 0027, addendum: the text as it is, a JSON string parsed, and never an error.
        Assert.Contains("404 => new NamesArmsResult.NotFound(TryReadString(response, __body, _json)),", Client.Value.Source);
        Assert.DoesNotContain("TryReadJson", Client.Value.Source);
    }

    [Fact]
    public void A_Body_That_Is_No_String_Is_Read_As_Before()
    {
        var source = Client.Value.Source;

        // A success body that has to be there is read from the stream (#297).
        Assert.Contains("DeserializeAsync<string[]>(", source);
        Assert.Contains("DeserializeAsync<global::System.Guid?>(", source);
        Assert.DoesNotContain("ReadJson<string>(", source);
        Assert.DoesNotContain("DeserializeAsync<string>(", source);
    }

    [Fact]
    public void Only_A_Client_Class_With_A_String_Response_Has_The_Reader()
    {
        var source = Client.Value.Source;

        Assert.Equal(1, source.Split("private static string? ReadString(").Length - 1);
        Assert.True(source.IndexOf("private static string? ReadString(", StringComparison.Ordinal) > source.IndexOf("public sealed class NamesClient", StringComparison.Ordinal));
    }

    private static async Task<object?> OneAsync(string? contentType, string text, Encoding? encoding = null)
    {
        var type = Client.Value.Assembly.GetType("MyApp.Client.Rest.NamesClient", throwOnError: true)!;
        using var http = new HttpClient(new Answer(contentType, text, encoding: encoding)) { BaseAddress = new Uri("http://localhost/") };
        var task = (Task)type.GetMethod("OneAsync")!.Invoke(Activator.CreateInstance(type, http, null), [CancellationToken.None])!;
        await task;
        return GeneratedResults.OfOneArm(GeneratedResults.ResultOf(task));
    }

    [Theory]
    [InlineData("text/plain; charset=utf-8", "plain", "plain")]
    [InlineData("text/plain; charset=utf-8", "123", "123")]
    [InlineData("text/plain; charset=utf-8", "\"q\"", "\"q\"")]
    [InlineData("text/plain", "", "")]
    [InlineData("text/html", "<b>x</b>", "<b>x</b>")]
    [InlineData("application/json; charset=utf-8", "\"plain\"", "plain")]
    [InlineData("application/json", "\"123\"", "123")]
    [InlineData("application/json", "\"\\\"q\\\"\"", "\"q\"")]
    [InlineData("application/vnd.api+json", "\"x\"", "x")]
    // Without a content type nothing says that the text is JSON: it is taken as it is, and
    // text that is a JSON string as well keeps its quotes.
    [InlineData(null, "\"quoted\"", "\"quoted\"")]
    [InlineData(null, "plain", "plain")]
    [InlineData(null, "123", "123")]
    [InlineData(null, "\"open", "\"open")]
    [InlineData(null, "", "")]
    public async Task The_Content_Type_Says_Whether_The_Text_Is_Json(string? contentType, string text, string value)
    {
        Assert.Equal(value, await OneAsync(contentType, text));
    }

    [Fact]
    public async Task Json_It_Claims_To_Be_And_Is_Not_Is_An_Error_As_For_Every_Success_Arm()
    {
        await Assert.ThrowsAsync<System.Text.Json.JsonException>(() => OneAsync("application/json", "plain"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => OneAsync("application/json", "null"));
    }

    [Fact]
    public async Task Text_In_Another_Charset_Is_Decoded_With_It()
    {
        Assert.Equal("gr\u00FC\u00DFe", await OneAsync("text/plain; charset=iso-8859-1", "gr\u00FC\u00DFe", Encoding.Latin1));
    }

    [Theory]
    [InlineData("text/plain; charset=utf-8", "reason", "reason")]
    [InlineData("application/json; charset=utf-8", "\"reason\"", "reason")]
    [InlineData(null, "\"quoted\"", "\"quoted\"")]
    // No body, JSON that is no string, and JSON that is none: the status alone.
    [InlineData("text/plain", "", null)]
    [InlineData("application/problem+json", "{\"title\":\"Not Found\"}", null)]
    [InlineData("application/json", "<html>", null)]
    [InlineData("application/json", "null", null)]
    public async Task An_Error_Arm_Has_Its_String_As_Text_Or_From_Json_And_Never_Throws(string? contentType, string text, string? value)
    {
        var type = Client.Value.Assembly.GetType("MyApp.Client.Rest.NamesClient", throwOnError: true)!;
        using var http = new HttpClient(new Answer(contentType, text, HttpStatusCode.NotFound)) { BaseAddress = new Uri("http://localhost/") };
        var task = (Task)type.GetMethod("ArmsAsync")!.Invoke(Activator.CreateInstance(type, http, null), [1, CancellationToken.None])!;
        await task;
        var arm = task.GetType().GetProperty("Result")!.GetValue(task)!;

        Assert.Equal("NotFound", arm.GetType().Name);
        Assert.Equal(value, arm.GetType().GetProperty("Value")!.GetValue(arm));
    }

    private sealed class Answer(string? contentType, string text, HttpStatusCode status = HttpStatusCode.OK, Encoding? encoding = null) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var content = new ByteArrayContent((encoding ?? Encoding.UTF8).GetBytes(text));
            if (contentType is not null)
                content.Headers.TryAddWithoutValidation("Content-Type", contentType);
            return Task.FromResult(new HttpResponseMessage(status) { Content = content });
        }
    }
}
