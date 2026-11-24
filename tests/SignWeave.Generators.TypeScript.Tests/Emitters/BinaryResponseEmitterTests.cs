using SignWeave.Core.IR;
using SignWeave.Generators.TypeScript.Emitters;

namespace SignWeave.Generators.TypeScript.Tests.Emitters;

/// <summary>#115, ADR 0026: a binary response arm is read with readFile() and typed as Blob.</summary>
public sealed class BinaryResponseEmitterTests
{
    private static readonly GeneratorOptions Options = new() { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", EmitBanner = false };

    private static string Emit(params RestResponse[] responses)
    {
        var model = new Model
        {
            Header = new ModelHeader { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", SourceProjectName = "Test" },
            Types = [new RecordType
            {
                Id = new TypeId("Test.Problem"),
                Name = "Problem",
                Filter = FilterMetadata.Empty,
                SourceKind = RecordSourceKind.Record,
                Fields = [new FieldShape { Name = "title", Type = new PrimitiveRef(PrimitiveKind.String), IsRequired = true, Filter = FilterMetadata.Empty }],
            }],
            Hubs = [],
            Rest = [new RestResource
            {
                Name = "Files",
                RoutePrefix = "files",
                Operations = [new RestOperation
                {
                    Name = "Download",
                    Method = RestMethod.Get,
                    Path = "{name}",
                    Parameters = [new RestParameter { Name = "name", Type = new PrimitiveRef(PrimitiveKind.String), Location = RestParameterLocation.Path, IsRequired = true }],
                    Responses = responses,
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

    private static readonly RestResponse File = new() { StatusCode = 200, Type = new BinaryRef(), ContentType = "image/png" };

    [Fact]
    public void A_Single_File_Response_Returns_A_Blob_Read_By_ReadFile()
    {
        var client = Emit(File);

        Assert.Contains("download(name: string): Promise<Blob>;", client);
        Assert.Contains("if (response.status < 200 || response.status >= 300) throw new ApiError(response.status, await response.text());", client);
        Assert.Contains("return readFile(response);", client);
        Assert.Contains("import { ApiError, pathSegment, readFile } from \"./runtime/http-adapter\";", client);
        Assert.DoesNotContain("JSON.parse", client);
    }

    [Fact]
    public void A_File_Arm_Of_A_Union_Is_Read_Before_Any_Text()
    {
        var client = Emit(File, new RestResponse { StatusCode = 404, Type = new NamedTypeRef { Target = new TypeId("Test.Problem") } });

        Assert.Contains("{ status: 200; body: Blob; unexpected?: false } | { status: 404; body?: Problem; unexpected?: false }", client);
        Assert.Contains("case 200: return { status: 200, body: await readFile(response) };", client);
        Assert.Contains("case 404: { const __body = await tryReadJson<Problem>(response); return __body === undefined ? { status: 404 } : { status: 404, body: __body }; }", client);
        Assert.Contains("import { pathSegment, readFile, readUnexpected, tryReadJson } from \"./runtime/http-adapter\";", client);
        Assert.Contains("import type { Problem } from \"./schema\";", client);
    }

    [Fact]
    public void The_Client_Never_Reads_A_Body_Property()
    {
        Assert.DoesNotContain("response.body", Emit(File, new RestResponse { StatusCode = 404 }));
    }
}
