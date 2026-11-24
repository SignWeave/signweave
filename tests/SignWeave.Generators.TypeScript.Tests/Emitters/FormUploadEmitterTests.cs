using SignWeave.Core.IR;
using SignWeave.Generators.TypeScript.Emitters;

namespace SignWeave.Generators.TypeScript.Tests.Emitters;

/// <summary>#132, ADR 0026: a form body is one `form` object, sent as a FormData without Content-Type.</summary>
public sealed class FormUploadEmitterTests
{
    private static readonly GeneratorOptions Options = new() { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", EmitBanner = false };

    private static string Emit(RestForm form)
    {
        var model = new Model
        {
            Header = new ModelHeader { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", SourceProjectName = "Test" },
            Types = [new EnumType
            {
                Id = new TypeId("Test.Kind"),
                Name = "Kind",
                Filter = FilterMetadata.Empty,
                WireFormat = new IntegerEnumWireFormat(),
                Members = [new EnumMember { Name = "Report", IntegerValue = 0, WireName = "Report" }],
            }],
            Hubs = [],
            Rest = [new RestResource
            {
                Name = "Files",
                RoutePrefix = "files",
                Operations = [new RestOperation
                {
                    Name = "Upload",
                    Method = RestMethod.Post,
                    Path = "{id}",
                    Parameters = [new RestParameter { Name = "id", Type = new PrimitiveRef(PrimitiveKind.String), Location = RestParameterLocation.Path, IsRequired = true }],
                    Form = form,
                    Responses = [new RestResponse { StatusCode = 200, Type = new PrimitiveRef(PrimitiveKind.Int32), ContentType = "application/json" }],
                    Filter = FilterMetadata.Empty,
                }],
                Filter = FilterMetadata.Empty,
            }],
            Serialization = new SerializationContext
            {
                Rest = new JsonContext { PropertyNaming = NamingConvention.CamelCase, DefaultEnumNaming = NamingConvention.AsWritten },
                SignalR = new JsonContext { PropertyNaming = NamingConvention.CamelCase, DefaultEnumNaming = NamingConvention.AsWritten },
            },
        };
        return RestClientEmitter.Emit(model, Options).First(f => f.RelativePath == "rest-client.ts").Contents;
    }

    private static readonly RestForm Form = new()
    {
        Fields =
        [
            new RestFormField { Name = "file", Type = new BinaryRef(), IsRequired = true },
            new RestFormField { Name = "title", Type = new PrimitiveRef(PrimitiveKind.String), IsNullable = true },
            new RestFormField { Name = "attachments", Type = new ArrayTypeRef { Element = new BinaryRef() } },
            new RestFormField { Name = "tags", Type = new ListTypeRef { Element = new PrimitiveRef(PrimitiveKind.String), Shape = CollectionShape.List } },
            new RestFormField { Name = "kind", Type = new NamedTypeRef { Target = new TypeId("Test.Kind") }, IsRequired = true },
            new RestFormField { Name = "x-trace", Type = new PrimitiveRef(PrimitiveKind.String) },
        ],
    };

    [Fact]
    public void The_Form_Is_One_Typed_Parameter_In_The_Place_Of_A_Body()
    {
        var client = Emit(Form);

        Assert.Contains(
            "upload(id: string, form: { file: Blob; title?: string | null; attachments?: Blob[]; tags?: string[]; kind: Kind; \"x-trace\"?: string }): Promise<number>;",
            client);
        Assert.Contains("import type { Kind } from \"./schema\";", client);
    }

    [Fact]
    public void Each_Field_Is_Appended_By_Its_Form_Key()
    {
        var client = Emit(Form).Replace("\r\n", "\n");

        Assert.Contains("""
                        const __form = new FormData();
                        __form.append("file", form.file);
                        if (form.title != null) __form.append("title", String(form.title));
                        for (const __value of form.attachments ?? []) __form.append("attachments", __value);
                        for (const __value of form.tags ?? []) __form.append("tags", String(__value));
                        __form.append("kind", __KindMemberNames.get(form.kind) ?? String(form.kind));
                        if (form["x-trace"] != null) __form.append("x-trace", String(form["x-trace"]));
            """, client);
        // An enum is written by its C# member name, which form binding reads (#163).
        Assert.Contains("const __KindMemberNames: ReadonlyMap<unknown, string> = new Map<unknown, string>([[0, \"Report\"]]);", client);
        Assert.Contains("                body: __form,", client);
        Assert.DoesNotContain("Content-Type", client);
    }

    [Fact]
    public void A_Whole_Form_Is_Passed_As_FormData()
    {
        var client = Emit(new RestForm { IsRaw = true });

        Assert.Contains("upload(id: string, form: FormData): Promise<number>;", client);
        Assert.Contains("                body: form,", client);
    }
}
