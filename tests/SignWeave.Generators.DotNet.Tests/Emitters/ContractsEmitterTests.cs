using SignWeave.Core.IR;
using SignWeave.Generators.DotNet.Emitters;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Emitters;

public sealed class ContractsEmitterTests
{
    private static readonly GeneratorOptions DefaultOptions = new()
    {
        IrVersion = "0.1.0",
        GeneratorVersion = "0.1.0-test",
        RootNamespace = "Test.Generated",
        EmitBanner = false,
    };

    private static Model BuildModel(params TypeDefinition[] types) => BuildModel(stringEnumsEnabled: false, types);

    private static Model BuildModel(bool stringEnumsEnabled, params TypeDefinition[] types) => new()
    {
        Header = new ModelHeader { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", SourceProjectName = "Test" },
        Types = types,
        Hubs = [],
        Rest = [],
        Serialization = new SerializationContext
        {
            Rest = new JsonContext { PropertyNaming = NamingConvention.AsWritten, DefaultEnumNaming = NamingConvention.CamelCase, StringEnumsEnabled = stringEnumsEnabled },
            SignalR = new JsonContext { PropertyNaming = NamingConvention.AsWritten, DefaultEnumNaming = NamingConvention.CamelCase, StringEnumsEnabled = stringEnumsEnabled },
        },
    };

    [Fact]
    public void Emits_File_At_Contracts_Cs_Path()
    {
        var file = ContractsEmitter.Emit(BuildModel(), DefaultOptions);
        Assert.Equal("Contracts.cs", file.RelativePath);
    }

    [Fact]
    public void Wraps_Output_In_Contracts_Subnamespace()
    {
        var file = ContractsEmitter.Emit(BuildModel(), DefaultOptions);
        Assert.Contains("namespace Test.Generated.Contracts;", file.Contents);
    }

    [Fact]
    public void Emits_Sealed_Record_With_Positional_Parameters()
    {
        var record = new RecordType
        {
            Id = new TypeId("Test.Foo"),
            Name = "Foo",
            Filter = FilterMetadata.Empty,
            SourceKind = RecordSourceKind.Record,
            Fields =
            [
                new FieldShape { Name = "Name", Type = new PrimitiveRef(PrimitiveKind.String), IsRequired = true, Filter = FilterMetadata.Empty },
                new FieldShape { Name = "Quantity", Type = new PrimitiveRef(PrimitiveKind.Int32), IsRequired = false, IsNullable = true, Filter = FilterMetadata.Empty },
            ],
        };

        var file = ContractsEmitter.Emit(BuildModel(record), DefaultOptions);

        Assert.Contains("public sealed record Foo(string Name, [property: global::System.Text.Json.Serialization.JsonIgnore(Condition = global::System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] int? Quantity = null);", file.Contents);
    }

    // #92 — plain (non-polymorphic) inheritance.

    private static RecordType PlainRecord(string name, string? baseName, params (string Field, PrimitiveKind Kind)[] fields) => new()
    {
        Id = new TypeId("Test." + name),
        Name = name,
        Filter = FilterMetadata.Empty,
        SourceKind = RecordSourceKind.Class,
        BaseType = baseName is null ? null : new TypeId("Test." + baseName),
        Fields = fields.Select(f => new FieldShape { Name = f.Field, Type = new PrimitiveRef(f.Kind), IsRequired = true, Filter = FilterMetadata.Empty }).ToList(),
    };

    [Fact]
    public void Plain_Base_Is_Unsealed_And_Derived_Forwards_Its_Fields()
    {
        var baseDto = PlainRecord("BaseDto", null, ("BaseId", PrimitiveKind.Int32), ("BaseName", PrimitiveKind.String));
        var derivedDto = PlainRecord("DerivedDto", "BaseDto", ("Extra", PrimitiveKind.Boolean));

        var file = ContractsEmitter.Emit(BuildModel(baseDto, derivedDto), DefaultOptions);

        Assert.Contains("public record BaseDto(int BaseId, string BaseName);", file.Contents);
        Assert.Contains(
            "public sealed record DerivedDto(int BaseId, string BaseName, bool Extra) : BaseDto(BaseId, BaseName);",
            file.Contents);
    }

    [Fact]
    public void Plain_Two_Level_Inheritance_Forwards_Through_The_Middle_Record()
    {
        var root = PlainRecord("RootDto", null, ("RootId", PrimitiveKind.Int32));
        var middle = PlainRecord("MiddleDto", "RootDto", ("MiddleName", PrimitiveKind.String));
        var leaf = PlainRecord("LeafDto", "MiddleDto", ("LeafFlag", PrimitiveKind.Boolean));

        var file = ContractsEmitter.Emit(BuildModel(root, middle, leaf), DefaultOptions);

        Assert.Contains("public record RootDto(int RootId);", file.Contents);
        Assert.Contains("public record MiddleDto(int RootId, string MiddleName) : RootDto(RootId);", file.Contents);
        Assert.Contains(
            "public sealed record LeafDto(int RootId, string MiddleName, bool LeafFlag) : MiddleDto(RootId, MiddleName);",
            file.Contents);
    }

    // #43 / ADR 0016 — additional properties become a [JsonExtensionData] member, declared only
    // on the record that owns them.

    [Fact]
    public void Additional_Properties_Become_A_JsonExtensionData_Member_On_The_Declaring_Record_Only()
    {
        var problem = new RecordType
        {
            Id = new TypeId("Microsoft.AspNetCore.Mvc.ProblemDetails"),
            Name = "ProblemDetails",
            Filter = FilterMetadata.Empty,
            SourceKind = RecordSourceKind.Class,
            Fields = [new FieldShape { Name = "Title", WireName = "title", Type = new PrimitiveRef(PrimitiveKind.String), IsNullable = true, Filter = FilterMetadata.Empty }],
            AdditionalProperties = new AdditionalProperties { ValueType = new PrimitiveRef(PrimitiveKind.Object), MemberName = "Extensions" },
        };
        var derived = new RecordType
        {
            Id = new TypeId("Test.OutOfStockProblem"),
            Name = "OutOfStockProblem",
            Filter = FilterMetadata.Empty,
            SourceKind = RecordSourceKind.Class,
            BaseType = problem.Id,
            Fields = [new FieldShape { Name = "Sku", Type = new PrimitiveRef(PrimitiveKind.Int32), IsRequired = true, Filter = FilterMetadata.Empty }],
        };

        var file = ContractsEmitter.Emit(BuildModel(problem, derived), DefaultOptions);

        Assert.Contains("""
            public record ProblemDetails([property: global::System.Text.Json.Serialization.JsonPropertyName("title")] [property: global::System.Text.Json.Serialization.JsonIgnore(Condition = global::System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? Title = null)
            {
                [global::System.Text.Json.Serialization.JsonExtensionData]
                public global::System.Collections.Generic.Dictionary<string, global::System.Text.Json.JsonElement>? Extensions { get; init; }
            }
            """.ReplaceLineEndings("\n"), file.Contents.ReplaceLineEndings("\n"));
        Assert.Contains("public sealed record OutOfStockProblem(string? Title, int Sku) : ProblemDetails(Title);", file.Contents);
    }

    [Fact]
    public void Emits_JsonPropertyName_Only_For_Fields_With_A_WireName()
    {
        var record = new RecordType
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
        };

        var file = ContractsEmitter.Emit(BuildModel(record), DefaultOptions);

        Assert.Contains(
            "public sealed record WireDto([property: global::System.Text.Json.Serialization.JsonPropertyName(\"user_id\")] int UserId, string DisplayName);",
            file.Contents);
    }

    [Fact]
    public void Emits_Generic_Record_With_Type_Parameters()
    {
        var record = new RecordType
        {
            Id = new TypeId("Test.Page<T>"),
            Name = "Page",
            Filter = FilterMetadata.Empty,
            SourceKind = RecordSourceKind.Record,
            TypeParameters = [new TypeParameter("T")],
            Fields =
            [
                new FieldShape
                {
                    Name = "Items",
                    Type = new ListTypeRef { Element = new TypeParameterRef("T"), Shape = CollectionShape.ReadOnlyList },
                    IsRequired = true,
                    Filter = FilterMetadata.Empty,
                },
                new FieldShape
                {
                    Name = "NextCursor",
                    Type = new PrimitiveRef(PrimitiveKind.String),
                    IsRequired = false, IsNullable = true,
                    Filter = FilterMetadata.Empty,
                },
            ],
        };

        var file = ContractsEmitter.Emit(BuildModel(record), DefaultOptions);

        Assert.Contains("public sealed record Page<T>(global::System.Collections.Generic.IReadOnlyList<T> Items, [property: global::System.Text.Json.Serialization.JsonIgnore(Condition = global::System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? NextCursor = null);", file.Contents);
    }

    [Fact]
    public void Emits_Enum_With_JsonStringEnumConverter_Attribute()
    {
        var enumType = new EnumType
        {
            Id = new TypeId("Test.Status"),
            Name = "Status",
            Filter = FilterMetadata.Empty,
            WireFormat = new StringEnumWireFormat(NamingConvention.CamelCase),
            Members =
            [
                new EnumMember { Name = "Placed", IntegerValue = 0, WireName = "placed" },
                new EnumMember { Name = "Cancelled", IntegerValue = 1, WireName = "cancelled" },
            ],
        };

        // StringEnumsEnabled=true so the attribute is emitted.
        var file = ContractsEmitter.Emit(BuildModel(stringEnumsEnabled: true, enumType), DefaultOptions);

        Assert.Contains("[global::System.Text.Json.Serialization.JsonConverter(typeof(global::System.Text.Json.Serialization.JsonStringEnumConverter))]", file.Contents);
        Assert.Contains("public enum Status", file.Contents);
        Assert.Contains("Placed = 0,", file.Contents);
        Assert.Contains("Cancelled = 1,", file.Contents);
    }

    // I1 — TDD: enum attribute gated on StringEnumsEnabled

    [Fact]
    public void Enum_StringEnumsDisabled_Has_No_JsonConverter_Attribute()
    {
        var enumType = new EnumType
        {
            Id = new TypeId("Test.Category"),
            Name = "Category",
            Filter = FilterMetadata.Empty,
            WireFormat = new IntegerEnumWireFormat(),
            Members = [new EnumMember { Name = "A", IntegerValue = 0, WireName = "0" }],
        };

        // StringEnumsEnabled defaults to false via the overload — numeric enums, no attribute.
        var file = ContractsEmitter.Emit(BuildModel(enumType), DefaultOptions);

        Assert.DoesNotContain("JsonStringEnumConverter", file.Contents);
        Assert.Contains("public enum Category", file.Contents);
    }

    [Fact]
    public void Enum_StringEnumsEnabled_Has_JsonConverter_Attribute()
    {
        var enumType = new EnumType
        {
            Id = new TypeId("Test.Category"),
            Name = "Category",
            Filter = FilterMetadata.Empty,
            WireFormat = new StringEnumWireFormat(NamingConvention.CamelCase),
            Members = [new EnumMember { Name = "A", IntegerValue = 0, WireName = "a" }],
        };

        var file = ContractsEmitter.Emit(BuildModel(stringEnumsEnabled: true, enumType), DefaultOptions);

        Assert.Contains("[global::System.Text.Json.Serialization.JsonConverter(typeof(global::System.Text.Json.Serialization.JsonStringEnumConverter))]", file.Contents);
        Assert.Contains("public enum Category", file.Contents);
    }

    [Fact]
    public void Emits_Enum_With_Explicit_Integer_Values_For_Numeric_Format()
    {
        // TDD: Enums with non-sequential explicit values should emit `Name = IntegerValue`.
        // This ensures generated C# enum matches source explicit values (e.g. Status { Active = 2, Suspended = 4 }).
        var enumType = new EnumType
        {
            Id = new TypeId("Test.Status"),
            Name = "Status",
            Filter = FilterMetadata.Empty,
            WireFormat = new IntegerEnumWireFormat(),
            Members =
            [
                new EnumMember { Name = "Active", IntegerValue = 2, WireName = "2" },
                new EnumMember { Name = "Suspended", IntegerValue = 4, WireName = "4" },
            ],
        };

        var file = ContractsEmitter.Emit(BuildModel(enumType), DefaultOptions);

        // Must emit explicit integer values, not implicit 0,1.
        Assert.Contains("Active = 2,", file.Contents);
        Assert.Contains("Suspended = 4,", file.Contents);
    }

    [Fact]
    public void Emits_Polymorphic_Base_With_JsonPolymorphic_And_JsonDerivedType_Attributes()
    {
        var baseRecord = new RecordType
        {
            Id = new TypeId("Test.Payment"),
            Name = "Payment",
            Filter = FilterMetadata.Empty,
            SourceKind = RecordSourceKind.Record,
            IsAbstract = true,
            Fields = [],
        };
        var cardRecord = new RecordType
        {
            Id = new TypeId("Test.CardPayment"),
            Name = "CardPayment",
            Filter = FilterMetadata.Empty,
            SourceKind = RecordSourceKind.Record,
            Fields = [new FieldShape { Name = "Brand", Type = new PrimitiveRef(PrimitiveKind.String), IsRequired = true, Filter = FilterMetadata.Empty }],
        };
        var cashRecord = new RecordType
        {
            Id = new TypeId("Test.CashPayment"),
            Name = "CashPayment",
            Filter = FilterMetadata.Empty,
            SourceKind = RecordSourceKind.Record,
            Fields = [],
        };
        var union = new UnionType
        {
            Id = new TypeId("Test.Payment:union"),
            Name = "Payment",
            Filter = FilterMetadata.Empty,
            Discriminator = new DiscriminatorStrategy
            {
                PropertyName = "type",
                Mapping = new Dictionary<string, TypeId>(StringComparer.Ordinal)
                {
                    ["card"] = new TypeId("Test.CardPayment"),
                    ["cash"] = new TypeId("Test.CashPayment"),
                },
            },
            Variants =
            [
                new UnionVariant { Discriminator = "card", Target = new TypeId("Test.CardPayment") },
                new UnionVariant { Discriminator = "cash", Target = new TypeId("Test.CashPayment") },
            ],
        };

        var file = ContractsEmitter.Emit(BuildModel(baseRecord, cardRecord, cashRecord, union), DefaultOptions);

        // Base record decorated with attributes:
        Assert.Contains("[global::System.Text.Json.Serialization.JsonPolymorphic(TypeDiscriminatorPropertyName = \"type\")]", file.Contents);
        Assert.Contains("[global::System.Text.Json.Serialization.JsonDerivedType(typeof(CardPayment), \"card\")]", file.Contents);
        Assert.Contains("[global::System.Text.Json.Serialization.JsonDerivedType(typeof(CashPayment), \"cash\")]", file.Contents);

        // Base is abstract:
        Assert.Contains("public abstract record Payment", file.Contents);

        // Variants inherit:
        Assert.Contains("public sealed record CardPayment(string Brand) : Payment;", file.Contents);
        Assert.Contains("public sealed record CashPayment : Payment;", file.Contents);
    }

    // I40 — TDD: derived positional record whose polymorphic base has its own fields
    // (issue #40 / a consumer's `JobCommand(JobId)` -> `PrintCommand(JobId, Message)`).

    [Fact]
    public void Derived_Record_With_Parameterized_Base_Forwards_Base_Ctor_Params()
    {
        var baseRecord = new RecordType
        {
            Id = new TypeId("Test.JobCommand"),
            Name = "JobCommand",
            Filter = FilterMetadata.Empty,
            SourceKind = RecordSourceKind.Record,
            IsAbstract = true,
            Fields = [new FieldShape { Name = "JobId", Type = new PrimitiveRef(PrimitiveKind.Guid), IsRequired = true, Filter = FilterMetadata.Empty }],
        };
        var printRecord = new RecordType
        {
            Id = new TypeId("Test.PrintCommand"),
            Name = "PrintCommand",
            Filter = FilterMetadata.Empty,
            SourceKind = RecordSourceKind.Record,
            // Extraction only reports PrintCommand's *own* member — JobId is
            // inherited, not redeclared, matching real Roslyn symbol behavior.
            Fields = [new FieldShape { Name = "Message", Type = new PrimitiveRef(PrimitiveKind.String), IsRequired = true, Filter = FilterMetadata.Empty }],
        };
        var union = new UnionType
        {
            Id = new TypeId("Test.JobCommand:union"),
            Name = "JobCommand",
            Filter = FilterMetadata.Empty,
            Discriminator = new DiscriminatorStrategy
            {
                PropertyName = "type",
                Mapping = new Dictionary<string, TypeId>(StringComparer.Ordinal) { ["print"] = new TypeId("Test.PrintCommand") },
            },
            Variants = [new UnionVariant { Discriminator = "print", Target = new TypeId("Test.PrintCommand") }],
        };

        var file = ContractsEmitter.Emit(BuildModel(baseRecord, printRecord, union), DefaultOptions);

        // Base record keeps its own primary ctor, unaffected.
        Assert.Contains("public abstract record JobCommand(global::System.Guid JobId);", file.Contents);

        // Derived record's primary ctor includes the forwarded base field ahead of its own,
        // and the base call forwards it by name — this is the exact syntax CS1729 requires.
        Assert.Contains(
            "public sealed record PrintCommand(global::System.Guid JobId, string Message) : JobCommand(JobId);",
            file.Contents);
    }

    [Fact]
    public void Derived_Record_With_Zero_Field_Base_Still_Emits_No_Argument_List()
    {
        // Regression guard: bases with no fields of their own (e.g. BlockContent in the #40 consumer's
        // schema) must keep emitting `: Base` with no parens — a zero-arg forwarding list
        // would be as invalid as the missing one this fix addresses.
        var baseRecord = new RecordType
        {
            Id = new TypeId("Test.BlockContent"),
            Name = "BlockContent",
            Filter = FilterMetadata.Empty,
            SourceKind = RecordSourceKind.Record,
            IsAbstract = true,
            Fields = [],
        };
        var variantRecord = new RecordType
        {
            Id = new TypeId("Test.ImageContent"),
            Name = "ImageContent",
            Filter = FilterMetadata.Empty,
            SourceKind = RecordSourceKind.Record,
            Fields = [new FieldShape { Name = "ImagePath", Type = new PrimitiveRef(PrimitiveKind.String), IsRequired = true, Filter = FilterMetadata.Empty }],
        };
        var union = new UnionType
        {
            Id = new TypeId("Test.BlockContent:union"),
            Name = "BlockContent",
            Filter = FilterMetadata.Empty,
            Discriminator = new DiscriminatorStrategy
            {
                PropertyName = "type",
                Mapping = new Dictionary<string, TypeId>(StringComparer.Ordinal) { ["image"] = new TypeId("Test.ImageContent") },
            },
            Variants = [new UnionVariant { Discriminator = "image", Target = new TypeId("Test.ImageContent") }],
        };

        var file = ContractsEmitter.Emit(BuildModel(baseRecord, variantRecord, union), DefaultOptions);

        Assert.Contains("public sealed record ImageContent(string ImagePath) : BlockContent;", file.Contents);
    }

    [Fact]
    public void Emits_Obsolete_Attribute_On_Record_And_Enum_With_Pragma_Suppression()
    {
        var record = new RecordType
        {
            Id = new TypeId("Test.OldDto"),
            Name = "OldDto",
            Obsolete = new Obsolescence { Message = "Use NewDto instead." },
            Fields = [new FieldShape { Name = "Name", Type = new PrimitiveRef(PrimitiveKind.String), IsRequired = true, Filter = FilterMetadata.Empty }],
            SourceKind = RecordSourceKind.Record,
            Filter = FilterMetadata.Empty,
        };
        var bareEnum = new EnumType
        {
            Id = new TypeId("Test.Legacy"),
            Name = "Legacy",
            Obsolete = new Obsolescence(),   // bare [Obsolete] — no message, no error
            WireFormat = new IntegerEnumWireFormat(),
            Members = [new EnumMember { Name = "A", IntegerValue = 0, WireName = "A" }],
            Filter = FilterMetadata.Empty,
        };

        var file = ContractsEmitter.Emit(BuildModel(record, bareEnum), DefaultOptions);

        Assert.Contains("[global::System.Obsolete(\"Use NewDto instead.\")]", file.Contents);
        Assert.Contains("[global::System.Obsolete]\npublic enum Legacy", file.Contents.Replace("\r\n", "\n"));
        // The file itself may reference obsolete types (fields, JsonDerivedType) —
        // suppress self-inflicted CS0618 without affecting consumer call sites.
        Assert.Contains("#pragma warning disable CS0612, CS0618, CS0619", file.Contents);
    }

    [Fact]
    public void No_Pragma_Suppression_Without_Obsolete_Types()
    {
        var record = new RecordType
        {
            Id = new TypeId("Test.Foo"),
            Name = "Foo",
            Fields = [],
            SourceKind = RecordSourceKind.Record,
            Filter = FilterMetadata.Empty,
        };

        var file = ContractsEmitter.Emit(BuildModel(record), DefaultOptions);

        Assert.DoesNotContain("#pragma warning disable", file.Contents);
    }
}
