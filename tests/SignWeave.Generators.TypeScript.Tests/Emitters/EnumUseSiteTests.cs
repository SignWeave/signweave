using SignWeave.Core.IR;
using SignWeave.Generators.TypeScript.Emitters;

namespace SignWeave.Generators.TypeScript.Tests.Emitters;

/// <summary>
/// #117, ADR 0023: a field whose property-level converter sets a different enum wire format than
/// the enum's own is typed by the values on the wire at that field, and explicit member names are
/// what string enums carry.
/// </summary>
public sealed class EnumUseSiteTests
{
    private static readonly EnumType Priority = new()
    {
        Id = new TypeId("Test.Priority"),
        Name = "Priority",
        Filter = FilterMetadata.Empty,
        WireFormat = new IntegerEnumWireFormat(),
        Members =
        [
            new EnumMember { Name = "Low", IntegerValue = 0, WireName = "Low" },
            new EnumMember { Name = "PickUp", IntegerValue = 1, WireName = "PickUp", ExplicitWireName = "pick-up" },
        ],
    };

    private static readonly EnumType Status = new()
    {
        Id = new TypeId("Test.Status"),
        Name = "Status",
        Filter = FilterMetadata.Empty,
        WireFormat = new StringEnumWireFormat(NamingConvention.CamelCase),
        Members =
        [
            new EnumMember { Name = "Open", IntegerValue = 0, WireName = "open" },
            new EnumMember { Name = "NextDay", IntegerValue = 3, WireName = "next-day", ExplicitWireName = "next-day" },
        ],
    };

    private static string Emit(params FieldShape[] fields)
    {
        var record = new RecordType { Id = new TypeId("Test.Dto"), Name = "Dto", SourceKind = RecordSourceKind.Record, Fields = fields, Filter = FilterMetadata.Empty };
        var model = new Model
        {
            Header = new ModelHeader { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", SourceProjectName = "Test" },
            Types = [Priority, Status, record],
            Hubs = [],
            Rest = [],
            Serialization = new SerializationContext
            {
                Rest = new JsonContext { PropertyNaming = NamingConvention.AsWritten, DefaultEnumNaming = NamingConvention.CamelCase },
                SignalR = new JsonContext { PropertyNaming = NamingConvention.AsWritten, DefaultEnumNaming = NamingConvention.CamelCase },
            },
        };
        return SchemaEmitter.Emit(model, new GeneratorOptions { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", EmitBanner = false }).Contents;
    }

    private static FieldShape Field(string name, string enumId, EnumWireFormat? format, bool nullable = false) => new()
    {
        Name = name,
        Type = new NamedTypeRef { Target = new TypeId(enumId) },
        IsRequired = true,
        IsNullable = nullable,
        EnumWireFormat = format,
        Filter = FilterMetadata.Empty,
    };

    [Fact]
    public void String_Override_On_A_Numeric_Enum_Is_The_Union_Of_Its_Names_As_Written()
    {
        var schema = Emit(Field("Priority", "Test.Priority", new StringEnumWireFormat(NamingConvention.AsWritten)));

        Assert.Contains("Priority: \"Low\" | \"pick-up\";", schema);
    }

    [Fact]
    public void Integer_Override_On_A_String_Enum_Is_The_Union_Of_Its_Values()
    {
        var schema = Emit(Field("StatusCode", "Test.Status", new IntegerEnumWireFormat(), nullable: true));

        Assert.Contains("StatusCode: 0 | 3 | null;", schema);
    }

    [Fact]
    public void As_Written_Override_On_A_Camel_Case_Enum_Uses_The_Names_As_Written()
    {
        var schema = Emit(Field("RawStatus", "Test.Status", new StringEnumWireFormat(NamingConvention.AsWritten)));

        Assert.Contains("RawStatus: \"Open\" | \"next-day\";", schema);
    }

    [Fact]
    public void A_Field_Without_Override_Or_With_The_Same_Format_Keeps_The_Enum_Type()
    {
        var schema = Emit(
            Field("Plain", "Test.Priority", null),
            Field("Same", "Test.Priority", new IntegerEnumWireFormat()));

        Assert.Contains("Plain: Priority;", schema);
        Assert.Contains("Same: Priority;", schema);
    }

    [Fact]
    public void String_Enum_Carries_Explicit_Member_Names()
    {
        var schema = Emit(Field("Status", "Test.Status", null));

        Assert.Contains("export type Status = \"open\" | \"next-day\";", schema);
    }
}
