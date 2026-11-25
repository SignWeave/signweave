#pragma warning disable IDE0005
using SignWeave.Core.IR;
using Xunit;
#pragma warning restore IDE0005

namespace SignWeave.Generators.TypeScript.Tests;

public sealed class TypeScriptGeneratorTests
{
    [Fact]
    public void Generates_All_Six_Files_From_Minimal_Model()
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

        Assert.Equal(6, files.Count);
        Assert.Contains(files, f => f.RelativePath == "client.ts");
        Assert.Contains(files, f => f.RelativePath == "schema.ts");
        Assert.Contains(files, f => f.RelativePath == "rest-client.ts");
        Assert.Contains(files, f => f.RelativePath == "runtime/http-adapter.ts");
        Assert.Contains(files, f => f.RelativePath == "runtime/http-client.ts");
        Assert.Contains(files, f => f.RelativePath == "hub-client.ts");

        // None of the six should be empty.
        Assert.All(files, f => Assert.False(string.IsNullOrWhiteSpace(f.Contents), $"{f.RelativePath} is empty"));
    }

    [Fact]
    public void A_Rest_Only_Model_Emits_No_Hub_Client_And_No_SignalR_Import()
    {
        // #71, ADR 0024 decision 2: a REST-only consumer must not need @microsoft/signalr.
        var model = new Model
        {
            Header = new ModelHeader { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", SourceProjectName = "Smoke" },
            Types = [],
            Hubs = [],
            Rest = [new RestResource { Name = "Smoke", RoutePrefix = "smoke", Operations = [], Filter = FilterMetadata.Empty }],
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

        Assert.Equal(["client.ts", "rest-client.ts", "runtime/http-adapter.ts", "runtime/http-client.ts", "schema.ts"], files.Select(f => f.RelativePath).Order());
        Assert.All(files, f => Assert.DoesNotContain("@microsoft/signalr", f.Contents));
        Assert.All(files, f => Assert.DoesNotContain("hub-client", f.Contents));
    }
}
