using System.Text.Json;
using System.Text.Json.Serialization;
using SignWeave.Core.IR;
using SignWeave.Generators.DotNet.Emitters;
using SignWeave.Generators.DotNet.Tests.Fixtures;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #117, ADR 0023: the generated contracts read and write exactly the enum values the server puts
/// on the wire — options converter, property-level converters, [JsonStringEnumMemberName], and a
/// type-level converter with a naming policy.
/// </summary>
public sealed class EnumWireRoundTripTests
{
    private static readonly EnumType Shipping = new()
    {
        Id = new TypeId("Test.Shipping"),
        Name = "Shipping",
        Filter = FilterMetadata.Empty,
        WireFormat = new StringEnumWireFormat(NamingConvention.CamelCase),
        Members =
        [
            new EnumMember { Name = "Standard", IntegerValue = 0, WireName = "standard" },
            new EnumMember { Name = "NextDay", IntegerValue = 1, WireName = "nextDay" },
            new EnumMember { Name = "PickUp", IntegerValue = 2, WireName = "pick-up", ExplicitWireName = "pick-up" },
        ],
    };

    private static readonly EnumType Priority = new()
    {
        Id = new TypeId("Test.Priority"),
        Name = "Priority",
        Filter = FilterMetadata.Empty,
        WireFormat = new IntegerEnumWireFormat(),
        Members = [new EnumMember { Name = "Low", IntegerValue = 0, WireName = "Low" }, new EnumMember { Name = "High", IntegerValue = 1, WireName = "High" }],
    };

    private static FieldShape Field(string name, EnumType type, EnumWireFormat? format = null) => new()
    {
        Name = name,
        Type = new NamedTypeRef { Target = type.Id },
        IsRequired = true,
        EnumWireFormat = format,
        Filter = FilterMetadata.Empty,
    };

    private static Model ModelOf(bool optionsConvertEnums, params TypeDefinition[] types) => new()
    {
        Header = new ModelHeader { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", SourceProjectName = "Test" },
        Types = types,
        Hubs = [],
        Rest = [],
        Serialization = new SerializationContext
        {
            Rest = new JsonContext { PropertyNaming = NamingConvention.CamelCase, DefaultEnumNaming = NamingConvention.CamelCase, StringEnumsEnabled = optionsConvertEnums },
            SignalR = new JsonContext { PropertyNaming = NamingConvention.CamelCase, DefaultEnumNaming = NamingConvention.CamelCase },
        },
    };

    private static Type CompileDto(Model model)
    {
        var contracts = ContractsEmitter.Emit(model, new GeneratorOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            RootNamespace = "Test.Generated",
            EmitBanner = false,
        });
        return GeneratedCodeCompiler.Compile([contracts]).GetType("Test.Generated.Contracts.Dto", throwOnError: true)!;
    }

    [Fact]
    public void Options_Converter_Property_Overrides_And_Member_Names_Round_Trip()
    {
        var dto = new RecordType
        {
            Id = new TypeId("Test.Dto"),
            Name = "Dto",
            SourceKind = RecordSourceKind.Record,
            Filter = FilterMetadata.Empty,
            Fields =
            [
                Field("Default", Shipping),
                Field("AsWritten", Shipping, new StringEnumWireFormat(NamingConvention.AsWritten)),
                Field("AsNumber", Shipping, new IntegerEnumWireFormat()),
                Field("Named", Shipping),
                Field("Prio", Priority, new StringEnumWireFormat(NamingConvention.AsWritten)),
            ],
        };
        var type = CompileDto(ModelOf(optionsConvertEnums: true, Shipping, Priority, dto));
        // What the generated client configures when the backend registers a camelCase enum converter.
        var options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        const string wire = """{"default":"nextDay","asWritten":"NextDay","asNumber":1,"named":"pick-up","prio":"High"}""";

        var value = JsonSerializer.Deserialize(wire, type, options)!;

        Assert.Equal("NextDay", type.GetProperty("Default")!.GetValue(value)!.ToString());
        Assert.Equal("NextDay", type.GetProperty("AsWritten")!.GetValue(value)!.ToString());
        Assert.Equal("NextDay", type.GetProperty("AsNumber")!.GetValue(value)!.ToString());
        Assert.Equal("PickUp", type.GetProperty("Named")!.GetValue(value)!.ToString());
        Assert.Equal("High", type.GetProperty("Prio")!.GetValue(value)!.ToString());
        Assert.Equal(wire, JsonSerializer.Serialize(value, type, options));
    }

    [Fact]
    public void Type_Level_Naming_Without_An_Options_Converter_Round_Trips()
    {
        // A converter subclass with JsonNamingPolicy.CamelCase on the enum, nothing in the options.
        var mood = new EnumType
        {
            Id = new TypeId("Test.Mood"),
            Name = "Mood",
            Filter = FilterMetadata.Empty,
            WireFormat = new StringEnumWireFormat(NamingConvention.CamelCase),
            Members = [new EnumMember { Name = "HappyDays", IntegerValue = 0, WireName = "happyDays" }],
        };
        var dto = new RecordType
        {
            Id = new TypeId("Test.Dto"),
            Name = "Dto",
            SourceKind = RecordSourceKind.Record,
            Filter = FilterMetadata.Empty,
            Fields = [Field("Mood", mood), Field("Prio", Priority)],
        };
        var type = CompileDto(ModelOf(optionsConvertEnums: false, mood, Priority, dto));
        var options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        const string wire = """{"mood":"happyDays","prio":1}""";

        var value = JsonSerializer.Deserialize(wire, type, options)!;

        Assert.Equal("HappyDays", type.GetProperty("Mood")!.GetValue(value)!.ToString());
        Assert.Equal(wire, JsonSerializer.Serialize(value, type, options));
    }

    [Theory]
    [InlineData(true, "9.0.*")]
    [InlineData(false, "8.0.*")]
    public void Client_Project_Takes_System_Text_Json_9_Only_When_Member_Names_Are_Emitted(bool memberNames, string version)
    {
        var shipping = memberNames ? Shipping : Shipping with { Members = [Shipping.Members[0], Shipping.Members[1]] };
        var csproj = CsprojEmitter.Emit(ModelOf(optionsConvertEnums: true, shipping), new GeneratorOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            RootNamespace = "Test.Generated",
        }).Contents;

        Assert.Contains($"<PackageReference Include=\"System.Text.Json\" Version=\"{version}\" />", csproj);
        // STJ 9 requires Microsoft.Bcl.AsyncInterfaces 9 on netstandard2.0 (NU1605 otherwise).
        Assert.Contains($"<PackageReference Include=\"Microsoft.Bcl.AsyncInterfaces\" Version=\"{version}\" />", csproj);
        Assert.Equal(memberNames, csproj.Contains("'$(TargetFramework)' == 'net8.0'", StringComparison.Ordinal));
    }
}
