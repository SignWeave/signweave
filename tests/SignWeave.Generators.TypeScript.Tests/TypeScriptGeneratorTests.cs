#pragma warning disable IDE0005
using SignWeave.Core.IR;
using Xunit;
#pragma warning restore IDE0005

namespace SignWeave.Generators.TypeScript.Tests;

public sealed class TypeScriptGeneratorTests
{
    [Fact]
    public void Generates_All_Four_Files_From_Minimal_Model()
    {
        var model = new Model
        {
            Header = new ModelHeader
            {
                IrVersion = "0.1.0",
                GeneratorVersion = "0.1.0-test",
                SourceProjectName = "Smoke",
            },
            Types =
            [
                new RecordType
                {
                    Id = new TypeId("Smoke.Foo"),
                    Name = "Foo",
                    Filter = FilterMetadata.Empty,
                    SourceKind = RecordSourceKind.Record,
                    Fields = [new FieldShape { Name = "Bar", Type = new PrimitiveRef(PrimitiveKind.String), IsRequired = true, Filter = FilterMetadata.Empty }],
                },
            ],
            Hubs =
            [
                new HubContract
                {
                    Name = "Smoke",
                    RoutePath = "/hubs/smoke",
                    ServerMethods = [],
                    ReceiverMethods = [],
                    Filter = FilterMetadata.Empty,
                },
            ],
            Rest =
            [
                new RestResource
                {
                    Name = "Smoke",
                    RoutePrefix = "smoke",
                    Operations = [],
                    Filter = FilterMetadata.Empty,
                },
            ],
            Serialization = new SerializationContext
            {
                Rest = new JsonContext { PropertyNaming = NamingConvention.AsWritten, DefaultEnumNaming = NamingConvention.AsWritten },
                SignalR = new JsonContext { PropertyNaming = NamingConvention.AsWritten, DefaultEnumNaming = NamingConvention.AsWritten },
            },
        };

        var files = global::SignWeave.Generators.TypeScript.TypeScriptGenerator.Generate(model, new GeneratorOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            EmitBanner = false,
        });

        Assert.Equal(4, files.Count);
        Assert.Contains(files, f => f.RelativePath == "schema.ts");
        Assert.Contains(files, f => f.RelativePath == "rest-client.ts");
        Assert.Contains(files, f => f.RelativePath == "runtime/http-adapter.ts");
        Assert.Contains(files, f => f.RelativePath == "hub-client.ts");

        // None of the four should be empty.
        Assert.All(files, f => Assert.False(string.IsNullOrWhiteSpace(f.Contents), $"{f.RelativePath} is empty"));
    }
}
