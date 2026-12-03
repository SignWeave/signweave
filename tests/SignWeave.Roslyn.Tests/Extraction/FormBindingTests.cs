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
            public sealed class ListForm { [FromForm(Name = "doc")] public IFormFile? Document { get; set; } public List<Address>? Addresses { get; set; } }
            public sealed class Req { public string Name { get; set; } }
            public sealed class Inner { public int X { get; set; } }
            public sealed class Level2 { public int Filter { get; set; } }
            public sealed class Report { public Inner Filter { get; set; } = new(); public int Year { get; set; } }
            public sealed class Clash { public int Filter { get; set; } public int Year { get; set; } }
            public sealed class Deeper { public Level2 In { get; set; } = new(); public int Year { get; set; } }
            public sealed class FileReport { public IFormFile? Filter { get; set; } public int Year { get; set; } }
            public sealed class OnlyObjects { public List<Address>? Items { get; set; } }
            public sealed class OnlyObjectsHolder { public OnlyObjects In { get; set; } = new(); public string? Note { get; set; } }
            public sealed class Doc { public IFormFile? File { get; set; } public string? Title { get; set; } }
            public sealed class DocHolder { public Doc In { get; set; } = new(); }
            public sealed class PointBinder : Microsoft.AspNetCore.Mvc.ModelBinding.IModelBinder
            {
                public System.Threading.Tasks.Task BindModelAsync(Microsoft.AspNetCore.Mvc.ModelBinding.ModelBindingContext context) => System.Threading.Tasks.Task.CompletedTask;
            }
            [ModelBinder(typeof(PointBinder))] public sealed class Point { public int X { get; set; } }
            public sealed class PointHolder { public Point? In { get; set; } public string? Note { get; set; } }
            public sealed class NameDto { public string? Name { get; set; } public int X { get; set; } }
            public sealed class ModeDto { public string? FilterMode { get; set; } public int X { get; set; } }
            [ModelBinder(typeof(PointBinder))] public sealed class Bound { public int V { get; set; } }
            [ModelBinder(typeof(PointBinder))] public sealed class BoundPair { public int V { get; set; } public int W { get; set; } }
            public sealed class Single { public int V { get; set; } }
            public sealed class Sources { [FromQuery] public int? Q { get; set; } public int X { get; set; } }
            public sealed class SourcesHolder { public Sources In { get; set; } = new(); }
            public sealed class Getters { public Req Got { get; } = new(); public Req Computed => new(); public Req? Maybe { get; set; } = new(); }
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
    public void A_Nested_Object_Is_A_Field_Sent_Member_By_Member()
    {
        // #294: model binding reads an object in a form from keys behind its name (address.Street).
        // Before, it was left out with SW2005.
        var result = Extract("""[HttpPost("u")] public int Upload([FromForm] NamedForm form) => 1;""");

        var fields = Upload(result).Form!.Fields;
        Assert.Equal("doc:file? address:Test.Address?", string.Join(" ", fields.Select(Describe)));
        Assert.Equal(["address.Street"], fields[1].Members!.Select(m => m.Key));
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SW2005");
    }

    /// <summary>The keys a form sends, its objects' members included.</summary>
    private static string Keys(RestForm form)
    {
        static IEnumerable<string> Of(IReadOnlyList<RestQueryMember> members) => members.SelectMany(m => m.Members is { } nested ? Of(nested) : [m.Key]);
        return string.Join(" ", form.Fields.SelectMany(f => f.Members is { } members ? Of(members) : [f.Key ?? f.Name]));
    }

    [Theory]
    // #294 (NestedMemberBindingTests): model binding reads a DTO behind its parameter's name as
    // soon as a key of the form is that name or is under it, and then none without. An explicit
    // name of the parameter is always the prefix.
    [InlineData("[FromForm] Report filter", "filter.filter.X filter.year")]
    [InlineData("[FromForm] Clash filter", "filter.filter filter.year")]
    [InlineData("[FromForm] Report report", "filter.X year")]
    // A name deeper down is no key under the parameter's name; a file part does not count.
    [InlineData("[FromForm] Deeper filter", "in.Filter year")]
    [InlineData("[FromForm] FileReport filter", "filter year")]
    [InlineData("[FromForm(Name = \"p\")] Report report", "p.filter.X p.year")]
    [InlineData("[FromForm, Bind(Prefix = \"p\")] Report report", "p.filter.X p.year")]
    [InlineData("[FromForm, ModelBinder(Name = \"p\")] Report report", "p.filter.X p.year")]
    [InlineData("[FromForm] NameDto name", "name.name name.x")]
    // An explicit empty name: no prefix, and no fallback to the parameter's name.
    [InlineData("[FromForm(Name = \"\")] NameDto name", "name x")]
    [InlineData("[FromForm, Bind(Prefix = \"\")] NameDto name", "name x")]
    // A member that only starts with the parameter's name is no key under it.
    [InlineData("[FromForm] ModeDto filter", "filterMode x")]
    // A binder of its own reads the keys it wants. One a provider registers can't be seen,
    // so a DTO whose only key is the parameter's name keeps it as it is.
    [InlineData("[FromForm] Bound v", "v")]
    [InlineData("[FromForm] BoundPair v", "v w")]
    [InlineData("[FromForm, ModelBinder(typeof(PointBinder))] Report filter", "filter.X year")]
    [InlineData("[FromForm] Single v", "v")]
    public void A_Forms_DTO_Is_Sent_Behind_The_Prefix_Model_Binding_Reads_It_Under(string parameter, string keys)
    {
        var form = Upload(Extract($$"""[HttpPost("u")] public int Upload({{parameter}}) => 1;""")).Form!;

        Assert.Equal(keys, Keys(form));
        // The fields keep their names: the client's form type does not change.
        Assert.DoesNotContain(form.Fields, f => f.Name.Contains('.'));
    }

    [Theory]
    // A DTO whose only key is the parameter's name is sent without a prefix, for a binder a
    // provider registers. Without one, MVC reads v.v and binds nothing from v=3 (#294,
    // NestedMemberBindingTests): SW2025 says so. No warning where a binder is visible, the
    // name is explicitly empty, the DTO has another key, or it is sent behind the prefix.
    [InlineData("[FromForm] Single v", true)]
    [InlineData("[FromForm] Bound v", false)]
    [InlineData("[FromForm, ModelBinder(typeof(PointBinder))] Single v", false)]
    [InlineData("[FromForm(Name = \"\")] Single v", false)]
    [InlineData("[FromForm] BoundPair v", false)]
    [InlineData("[FromForm] Report report", false)]
    [InlineData("[FromForm] NameDto name", false)]
    [InlineData("[FromForm] ModeDto filter", false)]
    public void A_Forms_DTO_Whose_Only_Key_Is_Its_Parameters_Name_Is_Reported(string parameter, bool reported)
    {
        var result = Extract($$"""[HttpPost("u")] public int Upload({{parameter}}) => 1;""");

        var warnings = result.Diagnostics.Where(d => d.Code == "SW2025").ToList();
        if (!reported)
        {
            Assert.Empty(warnings);
            return;
        }

        var warning = Assert.Single(warnings);
        Assert.Equal(
            "The form DTO 'v' is sent as 'v=…', its only key, which is the parameter's name. "
            + "MVC's own binding reads the DTO behind that name there ('v.v') and binds nothing from 'v', "
            + "unless a model binder registered through a provider reads the key. "
            + "Rename the parameter or the member, or put [ModelBinder(typeof(…))] on the type or the parameter, where SignWeave can see it.",
            warning.Message);
    }

    [Fact]
    public void An_Object_None_Of_Whose_Members_Can_Be_Sent_Is_Reported_Once_Member_By_Member()
    {
        var result = Extract("""[HttpPost("u")] public int Upload([FromForm] OnlyObjectsHolder form) => 1;""");

        Assert.Equal("note:String?", string.Join(" ", Upload(result).Form!.Fields.Select(Describe)));
        var warning = Assert.Single(result.Diagnostics, d => d.Code == "SW2005");
        Assert.StartsWith("'In.Items' is a collection of objects", warning.Message, StringComparison.Ordinal);
    }

    [Theory]
    // What model binding reads in an object of a form, but the client does not send, with the
    // reason: a file (the client's record has no file member), a type a model binder of its own
    // reads (only the binder knows its keys), a member read from the query.
    [InlineData("DocHolder", "in.Title", "'In.File' is a file inside an object, which the client does not send")]
    [InlineData("PointHolder", "note", "'In' is read by a model binder of its own (PointBinder)")]
    [InlineData("SourcesHolder", "in.X", "'In.Q' is bound from the query, not from the form")]
    public void A_Member_Of_A_Form_The_Client_Does_Not_Send_Is_Reported_With_Its_Reason(string dto, string keys, string message)
    {
        var result = Extract($$"""[HttpPost("u")] public int Upload([FromForm] {{dto}} form) => 1;""");

        Assert.Equal(keys, Keys(Upload(result).Form!));
        var warning = Assert.Single(result.Diagnostics, d => d.Code == "SW2005");
        Assert.StartsWith(message, warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_Object_Without_A_Setter_Is_Sent_Where_An_Auto_Property_Holds_It()
    {
        // #294 (NestedMemberBindingTests): model binding sets the members of the object it finds,
        // and refuses the form without a key it demands inside, also where the type admits null.
        var result = Extract("""[HttpPost("u")] public int Upload([FromForm] Getters form) => 1;""");

        var fields = Upload(result).Form!.Fields;
        Assert.Equal("got:Test.Req! maybe:Test.Req!", string.Join(" ", fields.Select(Describe)));
        Assert.True(fields[1].IsNullable);
        Assert.Equal("got.Name maybe.Name", Keys(Upload(result).Form!));
    }

    [Fact]
    public void A_Collection_Of_Objects_Is_Left_Out_Of_The_Form_With_A_Warning()
    {
        var result = Extract("""[HttpPost("u")] public int Upload([FromForm] ListForm form) => 1;""");

        Assert.Equal("doc:file?", string.Join(" ", Upload(result).Form!.Fields.Select(Describe)));
        var warning = Assert.Single(result.Diagnostics, d => d.Code == "SW2005");
        Assert.Equal("Files.Upload", warning.Subject);
        Assert.Contains("'Addresses'", warning.Message);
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
