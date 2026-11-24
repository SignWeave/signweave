using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #115, ADR 0026: an action that answers with a file (TypedResults.File/Stream, an MVC
/// FileResult, a returned Stream) has a binary response arm (<see cref="BinaryRef"/>) with the
/// content type its annotations declare.
/// </summary>
public sealed class FileResponseTests
{
    private static ExtractionResult Extract(string actions)
    {
        var compilation = CompilationFixture.Build($$"""
            using System.IO;
            using System.Threading.Tasks;
            using Microsoft.AspNetCore.Http;
            using Microsoft.AspNetCore.Http.HttpResults;
            using Microsoft.AspNetCore.Mvc;
            namespace Test;
            public sealed record Dto(int X);
            [ApiController, Route("t")] public sealed class TController : ControllerBase
            {
                [HttpGet("dto")] public Ok<Dto> GetDto() => default!;
                {{actions}}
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

    private static RestOperation GetFile(ExtractionResult result)
        => result.Model.Rest.Single().Operations.Single(o => o.Name == "GetFile");

    [Theory]
    [InlineData("[HttpGet(\"f\")] public Task<Results<FileContentHttpResult, NotFound>> GetFile() => default!;", new[] { 200, 404 })]
    [InlineData("[HttpGet(\"f\")] public FileStreamHttpResult GetFile() => default!;", new[] { 200 })]
    [InlineData("[HttpGet(\"f\")] public Results<PhysicalFileHttpResult, NotFound> GetFile() => default!;", new[] { 200, 404 })]
    [InlineData("[HttpGet(\"f\")] public Results<VirtualFileHttpResult, NotFound> GetFile() => default!;", new[] { 200, 404 })]
    [InlineData("[HttpGet(\"f\")] public PushStreamHttpResult GetFile() => default!;", new[] { 200 })]
    [InlineData("[HttpGet(\"f\"), ProducesResponseType(typeof(FileContentResult), StatusCodes.Status200OK)] public IActionResult GetFile() => default!;", new[] { 200 })]
    [InlineData("[HttpGet(\"f\")] public FileResult GetFile() => default!;", new[] { 200 })]
    [InlineData("[HttpGet(\"f\")] public PhysicalFileResult GetFile() => default!;", new[] { 200 })]
    [InlineData("[HttpGet(\"f\")] public ActionResult<FileStreamResult> GetFile() => default!;", new[] { 200 })]
    [InlineData("[HttpGet(\"f\")] public Task<Stream> GetFile() => default!;", new[] { 200 })]
    public void A_File_Response_Is_A_Binary_Arm(string action, int[] statuses)
    {
        var result = Extract(action);

        var operation = GetFile(result);
        Assert.Equal(statuses, operation.Responses.Select(r => r.StatusCode));
        var ok = operation.Responses.Single(r => r.StatusCode == 200);
        Assert.IsType<BinaryRef>(Assert.Single(ok.BodyTypes));
        Assert.Equal("application/octet-stream", ok.ContentType);
        Assert.DoesNotContain(result.Diagnostics, d => d.Subject == "T.GetFile");
    }

    [Fact]
    public void An_Annotation_Names_The_Content_Type()
    {
        var operation = GetFile(Extract("""
            [HttpGet("f"), ProducesResponseType(typeof(FileResult), StatusCodes.Status200OK, "image/png"), ProducesResponseType(StatusCodes.Status404NotFound)]
            public Task<Results<FileContentHttpResult, NotFound>> GetFile() => default!;
            """));

        var ok = operation.Responses.Single(r => r.StatusCode == 200);
        Assert.IsType<BinaryRef>(Assert.Single(ok.BodyTypes));
        Assert.Equal("image/png", ok.ContentType);
    }

    [Fact]
    public void Produces_Names_The_Content_Type()
    {
        var operation = GetFile(Extract("""[HttpGet("f"), Produces("text/csv")] public FileContentResult GetFile() => default!;"""));

        Assert.Equal("text/csv", operation.Responses.Single().ContentType);
    }

    [Fact]
    public void File_Types_Never_Reach_The_Model()
    {
        var result = Extract("""
            [HttpGet("f"), ProducesResponseType(typeof(FileResult), StatusCodes.Status200OK, "image/png")]
            public Task<Results<FileContentHttpResult, NotFound>> GetFile() => default!;
            [HttpGet("s")] public Stream GetStream() => default!;
            """);

        Assert.DoesNotContain(result.Model.Types, t => t.Id.Value.Contains("File", StringComparison.Ordinal) || t.Id.Value.Contains("Stream", StringComparison.Ordinal));
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SW4002");
    }

    [Theory]
    [InlineData("dotnet", "FileResponse")]
    [InlineData("typescript", "Blob")]
    [InlineData("typescript", "FileResponse")]
    public void The_Download_Type_Name_Is_Reserved_Once_The_Client_Has_Downloads(string target, string name)
    {
        var source = $$"""
            using Microsoft.AspNetCore.Http.HttpResults;
            using Microsoft.AspNetCore.Mvc;
            namespace Test;
            public sealed record {{name}}(string Url);
            [ApiController, Route("t")] public sealed class TController : ControllerBase
            {
                [HttpGet("meta")] public Ok<{{name}}> Meta() => default!;
                {{"{{FILE}}"}}
            }
            """;
        ExtractionResult Run(string file) => SymbolExtractor.ExtractFromCompilation(
            CompilationFixture.Build(source.Replace("{{FILE}}", file, StringComparison.Ordinal)),
            new ExtractionOptions { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", SourceProjectName = "Test", Target = target });

        Assert.NotNull(Run(string.Empty));
        var ex = Assert.Throws<ExtractionException>(() => Run("""[HttpGet("f")] public FileContentHttpResult GetFile() => default!;"""));
        Assert.Contains($"'{name}'", ex.Message);
    }

    [Fact]
    public void A_Byte_Array_Body_Stays_Json()
    {
        // System.Text.Json writes byte[] as a base64 string, so it is an ordinary JSON body.
        var result = Extract("""[HttpGet("b")] public Ok<byte[]> GetBytes() => default!;""");

        var ok = result.Model.Rest.Single().Operations.Single(o => o.Name == "GetBytes").Responses.Single();
        Assert.IsNotType<BinaryRef>(Assert.Single(ok.BodyTypes));
        Assert.Equal("application/json", ok.ContentType);
    }
}
