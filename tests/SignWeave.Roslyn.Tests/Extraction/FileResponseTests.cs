using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// The clients read JSON or text bodies only, so an operation whose success response is a file
/// (TypedResults.File/Stream, an MVC FileResult, a returned Stream) is left out of the client with
/// a warning instead of emitting a body type the client can neither compile nor parse.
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

    [Theory]
    [InlineData("[HttpGet(\"f\")] public Task<Results<FileContentHttpResult, NotFound>> GetFile() => default!;", "FileContentHttpResult")]
    [InlineData("[HttpGet(\"f\"), ProducesResponseType(typeof(FileResult), StatusCodes.Status200OK, \"image/png\"), ProducesResponseType(StatusCodes.Status404NotFound)] public Task<Results<FileContentHttpResult, NotFound>> GetFile() => default!;", "FileContentHttpResult")]
    [InlineData("[HttpGet(\"f\")] public FileStreamHttpResult GetFile() => default!;", "FileStreamHttpResult")]
    [InlineData("[HttpGet(\"f\")] public Results<PhysicalFileHttpResult, NotFound> GetFile() => default!;", "PhysicalFileHttpResult")]
    [InlineData("[HttpGet(\"f\")] public PushStreamHttpResult GetFile() => default!;", "PushStreamHttpResult")]
    [InlineData("[HttpGet(\"f\"), ProducesResponseType(typeof(FileContentResult), StatusCodes.Status200OK)] public IActionResult GetFile() => default!;", "FileContentResult")]
    [InlineData("[HttpGet(\"f\")] public FileResult GetFile() => default!;", "FileResult")]
    [InlineData("[HttpGet(\"f\")] public ActionResult<FileStreamResult> GetFile() => default!;", "FileStreamResult")]
    [InlineData("[HttpGet(\"f\")] public Task<Stream> GetFile() => default!;", "Stream")]
    public void Operation_Returning_A_File_Is_Left_Out_With_A_Warning(string action, string fileType)
    {
        var result = Extract(action);

        var operations = result.Model.Rest.Single().Operations;
        Assert.Equal(["GetDto"], operations.Select(o => o.Name));

        var warning = Assert.Single(result.Warnings, w => w.StartsWith("T.GetFile:", StringComparison.Ordinal));
        Assert.Contains(fileType, warning);
        Assert.Contains("left out of the generated client", warning);
        var diagnostic = Assert.Single(result.Diagnostics, d => d.Subject == "T.GetFile");
        Assert.Equal("SW2002", diagnostic.Code);
    }

    [Fact]
    public void File_Types_Never_Reach_The_Model()
    {
        var result = Extract("""
            [HttpGet("f"), ProducesResponseType(typeof(FileResult), StatusCodes.Status200OK, "image/png")]
            public Task<Results<FileContentHttpResult, NotFound>> GetFile() => default!;
            """);

        Assert.DoesNotContain(result.Model.Types, t => t.Id.Value.Contains("File", StringComparison.Ordinal));
    }

    [Fact]
    public void Byte_Array_Body_Stays_A_Json_Operation()
    {
        // System.Text.Json writes byte[] as a base64 string, so it is an ordinary JSON body.
        var result = Extract("""[HttpGet("b")] public Ok<byte[]> GetBytes() => default!;""");

        Assert.Contains(result.Model.Rest.Single().Operations, o => o.Name == "GetBytes");
        Assert.DoesNotContain(result.Warnings, w => w.StartsWith("T.GetBytes:", StringComparison.Ordinal));
    }
}
