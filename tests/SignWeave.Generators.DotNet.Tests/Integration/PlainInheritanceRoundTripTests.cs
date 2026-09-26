using System.Text.Json;
using SignWeave.Core.IR;
using SignWeave.Generators.DotNet.Emitters;
using SignWeave.Generators.DotNet.Tests.Fixtures;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #92: fields a DTO inherits from a plain (non-polymorphic) base class are on the wire,
/// so the generated derived record must bind them.
/// </summary>
public sealed class PlainInheritanceRoundTripTests
{
    private static RecordType Record(string name, string? baseName, params FieldShape[] fields) => new()
    {
        Id = new TypeId("Test." + name),
        Name = name,
        Filter = FilterMetadata.Empty,
        SourceKind = RecordSourceKind.Class,
        BaseType = baseName is null ? null : new TypeId("Test." + baseName),
        Fields = fields,
    };

    private static FieldShape Field(string name, PrimitiveKind kind, bool nullable = false) => new()
    {
        Name = name,
        Type = new PrimitiveRef(kind),
        IsRequired = true,
        IsNullable = nullable,
        Filter = FilterMetadata.Empty,
    };

    [Fact]
    public void Derived_Record_Binds_Inherited_Fields()
    {
        var model = new Model
        {
            Header = new ModelHeader { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", SourceProjectName = "Test" },
            Types =
            [
                Record("BaseDto", null, Field("BaseId", PrimitiveKind.Int32), Field("BaseName", PrimitiveKind.String, nullable: true)),
                Record("DerivedDto", "BaseDto", Field("Extra", PrimitiveKind.Boolean)),
            ],
            Hubs = [],
            Rest = [],
            Serialization = new SerializationContext
            {
                Rest = new JsonContext { PropertyNaming = NamingConvention.CamelCase, DefaultEnumNaming = NamingConvention.CamelCase },
                SignalR = new JsonContext { PropertyNaming = NamingConvention.CamelCase, DefaultEnumNaming = NamingConvention.CamelCase },
            },
        };
        var contracts = ContractsEmitter.Emit(model, new GeneratorOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            RootNamespace = "Test.Generated",
            EmitBanner = false,
        });
        var assembly = GeneratedCodeCompiler.Compile([contracts]);
        var derivedType = assembly.GetType("Test.Generated.Contracts.DerivedDto", throwOnError: true)!;
        var options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

        var dto = JsonSerializer.Deserialize("""{"baseId":1,"baseName":"b","extra":true}""", derivedType, options)!;

        Assert.Equal(1, derivedType.GetProperty("BaseId")!.GetValue(dto));
        Assert.Equal("b", derivedType.GetProperty("BaseName")!.GetValue(dto));
        Assert.Equal(true, derivedType.GetProperty("Extra")!.GetValue(dto));
        Assert.True(derivedType.IsAssignableTo(assembly.GetType("Test.Generated.Contracts.BaseDto", throwOnError: true)));
    }

    [Fact]
    public void Inherited_Wire_Name_Is_Declared_Once_On_The_Base_And_Still_Binds()
    {
        var baseId = Field("BaseId", PrimitiveKind.Int32) with { WireName = "base_id" };
        var model = new Model
        {
            Header = new ModelHeader { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", SourceProjectName = "Test" },
            Types = [Record("BaseDto", null, baseId), Record("DerivedDto", "BaseDto", Field("Extra", PrimitiveKind.Boolean))],
            Hubs = [],
            Rest = [],
            Serialization = new SerializationContext
            {
                Rest = new JsonContext { PropertyNaming = NamingConvention.CamelCase, DefaultEnumNaming = NamingConvention.CamelCase },
                SignalR = new JsonContext { PropertyNaming = NamingConvention.CamelCase, DefaultEnumNaming = NamingConvention.CamelCase },
            },
        };
        var contracts = ContractsEmitter.Emit(model, new GeneratorOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            RootNamespace = "Test.Generated",
            EmitBanner = false,
        });

        // The forwarded parameter binds to the inherited property; a [property:] target on it
        // would be an invalid attribute location (CS0657).
        Assert.Contains("public sealed record DerivedDto(int BaseId, bool Extra) : BaseDto(BaseId);", contracts.Contents);

        var derivedType = GeneratedCodeCompiler.Compile([contracts]).GetType("Test.Generated.Contracts.DerivedDto", throwOnError: true)!;
        var dto = JsonSerializer.Deserialize("""{"base_id":5,"extra":true}""", derivedType,
            new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase })!;
        Assert.Equal(5, derivedType.GetProperty("BaseId")!.GetValue(dto));
    }
}
