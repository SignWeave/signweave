using SignWeave.Core.IR;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests;

public sealed class DotNetGeneratorTests
{
    [Fact]
    public void Generates_All_Expected_Files_From_Minimal_Model()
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

        var files = DotNetGenerator.Generate(model, new GeneratorOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            RootNamespace = "Smoke.Client",
            EmitBanner = false,
        });

        Assert.Equal(13, files.Count);
        Assert.Contains(files, f => f.RelativePath == "Smoke.Client.csproj");
        Assert.Contains(files, f => f.RelativePath == "Directory.Build.props");
        Assert.Contains(files, f => f.RelativePath == "NuGet.config");
        Assert.Contains(files, f => f.RelativePath == "Internal/GlobalUsings.cs");
        Assert.Contains(files, f => f.RelativePath == "Contracts.cs");
        // The token is set on each request (#89): no handler of its own.
        Assert.DoesNotContain(files, f => f.RelativePath.StartsWith("Auth/", StringComparison.Ordinal));
        // The controller and the hub are named like the project, so the façade gets Api (#313):
        // SmokeClient is the controller's client.
        Assert.Contains(files, f => f.RelativePath == "Options/SmokeApiClientOptions.cs");
        Assert.Contains(files, f => f.RelativePath == "Rest/RestClients.cs");
        Assert.Contains(files, f => f.RelativePath == "ApiResult.cs");
        Assert.Contains(files, f => f.RelativePath == "Hubs/HubClients.cs");
        Assert.Contains(files, f => f.RelativePath == "SmokeApiClient.cs");
        Assert.Contains(files, f => f.RelativePath == "Extensions/SmokeApiClientServiceCollectionExtensions.cs");
        Assert.Contains(files, f => f.RelativePath == "Internal/Polyfills.cs");
        Assert.Contains(files, f => f.RelativePath == "README.md");

        // All files non-empty.
        Assert.All(files, f => Assert.False(string.IsNullOrWhiteSpace(f.Contents), $"{f.RelativePath} is empty"));
    }
}
