using System.Text.Json;
using SignWeave.Core.IR;
using SignWeave.Generators.DotNet.Emitters;
using SignWeave.Generators.DotNet.Tests.Fixtures;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// A <c>[JsonPropertyName]</c> override on the server (<see cref="FieldShape.WireName"/>) must
/// survive into the generated .NET contract: the client's naming policy may not rename it.
/// </summary>
public sealed class WireNameRoundTripTests
{
    private static Model BuildModel() => new()
    {
        Header = new ModelHeader { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", SourceProjectName = "Test" },
        Types =
        [
            new RecordType
            {
                Id = new TypeId("Test.WireDto"),
                Name = "WireDto",
                Filter = FilterMetadata.Empty,
                SourceKind = RecordSourceKind.Record,
                Fields =
                [
                    new FieldShape { Name = "UserId", WireName = "user_id", Type = new PrimitiveRef(PrimitiveKind.Int32), IsRequired = true, Filter = FilterMetadata.Empty },
                    new FieldShape { Name = "DisplayName", Type = new PrimitiveRef(PrimitiveKind.String), IsRequired = true, Filter = FilterMetadata.Empty },
                ],
            },
        ],
        Hubs = [],
        Rest = [],
        Serialization = new SerializationContext
        {
            Rest = new JsonContext { PropertyNaming = NamingConvention.CamelCase, DefaultEnumNaming = NamingConvention.CamelCase },
            SignalR = new JsonContext { PropertyNaming = NamingConvention.CamelCase, DefaultEnumNaming = NamingConvention.CamelCase },
        },
    };

    public static TheoryData<string, string> Policies => new()
    {
        { "camelCase", "displayName" },
        { "snake_case", "display_name" },
        { "asWritten", "DisplayName" },
    };

    [Theory]
    [MemberData(nameof(Policies))]
    public void Renamed_Member_Round_Trips_Under_Every_Naming_Policy(string policy, string displayNameKey)
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = policy switch
            {
                "camelCase" => JsonNamingPolicy.CamelCase,
                "snake_case" => JsonNamingPolicy.SnakeCaseLower,
                _ => null,
            },
        };
        var contracts = ContractsEmitter.Emit(BuildModel(), new GeneratorOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            RootNamespace = "Test.Generated",
            EmitBanner = false,
        });
        var dtoType = GeneratedCodeCompiler.Compile([contracts]).GetType("Test.Generated.Contracts.WireDto", throwOnError: true)!;

        var dto = JsonSerializer.Deserialize($$"""{"user_id":7,"{{displayNameKey}}":"a"}""", dtoType, options)!;
        var json = JsonSerializer.Serialize(dto, dtoType, options);

        Assert.Equal(7, dtoType.GetProperty("UserId")!.GetValue(dto));
        Assert.Equal("a", dtoType.GetProperty("DisplayName")!.GetValue(dto));
        Assert.Contains("\"user_id\":7", json);
    }
}
