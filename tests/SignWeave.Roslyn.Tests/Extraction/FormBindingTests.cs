using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #132, ADR 0026: an action that binds form data (IFormFile, IFormFileCollection, a collection of
/// IFormFile, [FromForm], a DTO with IFormFile members, IFormCollection) has a multipart form body
/// with one field per form value.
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
            public enum Kind { Report, Photo }
            public sealed record Dto(int X);
            public sealed record Address(string Street);
            public sealed record UploadForm(string Title, IFormFile Attachment);
            public sealed record ManyForm(string Title, List<IFormFile> Attachments, List<string>? Tags);
            public sealed record KindForm(Kind Kind, IFormFile File);
            public sealed class ComputedForm
            {
                public string Title { get; set; } = "";
                public string Slug => Title.ToLowerInvariant();
                public string? Hidden { get; private set; }
                public List<string> Tags { get; } = new();
                public string[] Marks { get; } = new string[0];
            }
            public sealed class NamedForm { [FromForm(Name = "doc")] public IFormFile? Document { get; set; } public Address? Address { get; set; } }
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

    private static RestOperation Upload(ExtractionResult result) => result.Model.Rest.Single().Operations.Single(o => o.Name == "Upload");

    private static string Describe(RestFormField field) => field.Type switch
    {
        BinaryRef => $"{field.Name}:file",
        ArrayTypeRef { Element: BinaryRef } => $"{field.Name}:files",
        PrimitiveRef p => $"{field.Name}:{p.Kind}",
        ListTypeRef { Element: PrimitiveRef p } => $"{field.Name}:{p.Kind}[]",
        NamedTypeRef n => $"{field.Name}:{n.Target.Value}",
        _ => $"{field.Name}:?",
    } + (field.IsRequired ? "!" : "?");

    [Theory]
    [InlineData("[HttpPost(\"u\")] public int Upload(IFormFile file, [FromForm] string name) => 1;", "file:file! name:String!")]
    [InlineData("[HttpPost(\"u\")] public int Upload(IFormFile? file) => 1;", "file:file?")]
    [InlineData("[HttpPost(\"u\")] public int Upload(IFormFileCollection files) => 1;", "files:files?")]
    [InlineData("[HttpPost(\"u\")] public int Upload(List<IFormFile> files) => 1;", "files:files?")]
    [InlineData("[HttpPost(\"u\")] public int Upload(IFormFile[] files) => 1;", "files:files?")]
    [InlineData("[HttpPost(\"u\")] public int Upload([FromForm] UploadForm form) => 1;", "title:String! attachment:file!")]
    [InlineData("[HttpPost(\"u\")] public int Upload(UploadForm form) => 1;", "title:String! attachment:file!")]
    [InlineData("[HttpPost(\"u\")] public int Upload(ManyForm form) => 1;", "title:String! attachments:files? tags:String[]?")]
    [InlineData("[HttpPost(\"u\")] public int Upload([FromForm(Name = \"doc\")] IFormFile file) => 1;", "doc:file!")]
    [InlineData("[HttpPost(\"u\")] public int Upload(KindForm form) => 1;", "kind:Test.Kind? file:file!")] // form binding leaves a missing enum at its default (#262)
    public void A_Form_Bound_Action_Has_A_Form_Body(string action, string fields)
    {
        var operation = Upload(Extract(action));

        Assert.NotNull(operation.Form);
        Assert.False(operation.Form!.IsRaw);
        Assert.Equal(fields, string.Join(" ", operation.Form.Fields.Select(Describe)));
        Assert.Null(operation.Body);
        Assert.Empty(operation.Parameters);
    }

    [Fact]
    public void Form_Values_And_Query_Values_Stay_Apart()
    {
        var operation = Upload(Extract("""[HttpPost("u/{id}")] public int Upload(int id, [FromForm] string name, [FromQuery] int page) => 1;"""));

        Assert.Equal(["name"], operation.Form!.Fields.Select(f => f.Name));
        Assert.Equal(["id:Path", "page:Query"], operation.Parameters.Select(p => $"{p.Name}:{p.Location}"));
    }

    [Fact]
    public void A_Whole_Form_Is_A_Raw_Form()
    {
        var operation = Upload(Extract("""[HttpPost("u")] public int Upload(IFormCollection form) => 1;"""));

        Assert.True(operation.Form!.IsRaw);
        Assert.Empty(operation.Form.Fields);
    }

    [Fact]
    public void A_Nested_Complex_Member_Is_Left_Out_Of_The_Form_With_A_Warning()
    {
        var result = Extract("""[HttpPost("u")] public int Upload([FromForm] NamedForm form) => 1;""");

        Assert.Equal("doc:file?", string.Join(" ", Upload(result).Form!.Fields.Select(Describe)));
        var warning = Assert.Single(result.Diagnostics, d => d.Code == "SW2005");
        Assert.Equal("Files.Upload", warning.Subject);
        Assert.Contains("'Address'", warning.Message);
    }

    [Fact]
    public void A_Member_Model_Binding_Never_Reads_Is_No_Form_Field()
    {
        // #199, ADR 0033: a value and an array need a public setter; a collection is filled in place.
        var result = Extract("""[HttpPost("u")] public int Upload([FromForm] ComputedForm form) => 1;""");

        Assert.Equal("title:String? tags:String[]?", string.Join(" ", Upload(result).Form!.Fields.Select(Describe)));
    }

    [Fact]
    public void Form_Dtos_Are_Not_Emitted_But_The_Types_Of_Their_Values_Are()
    {
        var result = Extract("""[HttpPost("u")] public int Upload([FromForm] KindForm form) => 1;""");

        Assert.DoesNotContain(result.Model.Types, t => t.Id.Value == "Test.KindForm");
        Assert.Contains(result.Model.Types, t => t.Id.Value == "Test.Kind");
        Assert.DoesNotContain(result.Diagnostics, d => d.Code is "SW2003" or "SW4002");
    }

    [Fact]
    public void Ordinary_Json_Actions_Are_Unaffected()
    {
        var operation = Extract("""[HttpPost("j")] public int Create([FromBody] Dto dto, [FromQuery] string? tag) => 1;""")
            .Model.Rest.Single().Operations.Single(o => o.Name == "Create");

        Assert.Null(operation.Form);
        Assert.NotNull(operation.Body);
    }
}
