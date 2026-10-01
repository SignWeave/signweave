using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #61 (step 1), ADR 0021: an action that binds form data (IFormFile, IFormFileCollection,
/// IFormCollection, a collection of IFormFile, [FromForm], or a DTO with IFormFile members) can't be
/// called by a JSON client, so it is left out with SW2003 instead of generating a method that sends
/// no file.
/// </summary>
public sealed class FormBindingTests
{
    private static ExtractionResult Extract(string actions)
    {
        var compilation = CompilationFixture.Build($$"""
            using System.Collections.Generic;
            using Microsoft.AspNetCore.Http;
            using Microsoft.AspNetCore.Mvc;
            namespace Test;
            public sealed record Dto(int X);
            public sealed record UploadForm(string Title, IFormFile Attachment);
            public sealed record ManyForm(string Title, List<IFormFile> Attachments);
            [ApiController, Route("files")] public sealed class FilesController : ControllerBase
            {
                [HttpGet("dto")] public ActionResult<Dto> Get() => default!;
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
    [InlineData("[HttpPost(\"u\")] public int Upload(IFormFile file, [FromForm] string name) => 1;", "'file': IFormFile", "'name': [FromForm]")]
    [InlineData("[HttpPost(\"u\")] public int Upload(IFormFileCollection files) => 1;", "'files': IFormFileCollection", null)]
    [InlineData("[HttpPost(\"u\")] public int Upload(IFormCollection form) => 1;", "'form': IFormCollection", null)]
    [InlineData("[HttpPost(\"u\")] public int Upload(List<IFormFile> files) => 1;", "'files': List<IFormFile>", null)]
    [InlineData("[HttpPost(\"u\")] public int Upload(IFormFile[] files) => 1;", "'files': IFormFile[]", null)]
    [InlineData("[HttpPost(\"u\")] public int Upload([FromForm] UploadForm form) => 1;", "'form': [FromForm]", null)]
    [InlineData("[HttpPost(\"u\")] public int Upload(UploadForm form) => 1;", "'form': UploadForm with IFormFile members", null)]
    [InlineData("[HttpPost(\"u\")] public int Upload(ManyForm form) => 1;", "'form': ManyForm with IFormFile members", null)]
    [InlineData("[HttpPost(\"u\")] public int Upload([FromForm] string name, [FromQuery] int page) => 1;", "'name': [FromForm]", null)]
    public void Form_Bound_Action_Is_Left_Out_With_A_Warning_Naming_Its_Parameters(string action, string expected, string? alsoExpected)
    {
        var result = Extract(action);

        Assert.Equal(["Get"], result.Model.Rest.Single().Operations.Select(o => o.Name));
        var warning = Assert.Single(result.Diagnostics, d => d.Subject == "Files.Upload");
        Assert.Equal("SW2003", warning.Code);
        Assert.Contains(expected, warning.Message);
        if (alsoExpected is not null)
            Assert.Contains(alsoExpected, warning.Message);
        Assert.Contains("left out of the generated client", warning.Message);
    }

    [Fact]
    public void Form_Dto_Used_Only_By_A_Skipped_Action_Is_Not_Emitted()
    {
        // Seeding the type graph from a skipped action would emit UploadForm with a dangling IFormFile field.
        var result = Extract("""[HttpPost("u")] public int Upload([FromForm] UploadForm form) => 1;""");

        Assert.DoesNotContain(result.Model.Types, t => t.Id.Value == "Test.UploadForm");
    }

    [Fact]
    public void Ordinary_Json_Actions_Are_Unaffected()
    {
        var result = Extract("""[HttpPost("j")] public int Create([FromBody] Dto dto, [FromQuery] string? tag) => 1;""");

        Assert.Contains(result.Model.Rest.Single().Operations, o => o.Name == "Create");
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SW2003");
    }
}
