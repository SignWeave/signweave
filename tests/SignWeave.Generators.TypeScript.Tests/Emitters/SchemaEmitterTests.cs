using SignWeave.Core.IR;
using SignWeave.Generators.TypeScript.Emitters;

namespace SignWeave.Generators.TypeScript.Tests.Emitters;

public sealed class SchemaEmitterTests
{
    private static GeneratorOptions DefaultOptions => new()
    {
        IrVersion = "0.1.0",
        GeneratorVersion = "0.1.0-test",
        EmitBanner = false,
    };

    private static Model BuildModel(params TypeDefinition[] types)
        => new()
        {
            Header = new ModelHeader
            {
                IrVersion = "0.1.0",
                GeneratorVersion = "0.1.0-test",
                SourceProjectName = "Test",
            },
            Types = types,
            Hubs = [],
            Rest = [],
            Serialization = new SerializationContext
            {
                Rest = new JsonContext { PropertyNaming = NamingConvention.AsWritten, DefaultEnumNaming = NamingConvention.CamelCase },
                SignalR = new JsonContext { PropertyNaming = NamingConvention.AsWritten, DefaultEnumNaming = NamingConvention.CamelCase },
            },
        };

    [Fact]
    public void Emits_Interface_For_Record_With_Required_Field()
    {
        var record = new RecordType
        {
            Id = new TypeId("Test.Foo"),
            Name = "Foo",
            Filter = FilterMetadata.Empty,
            SourceKind = RecordSourceKind.Record,
            Fields =
            [
                new FieldShape
                {
                    Name = "Name",
                    Type = new PrimitiveRef(PrimitiveKind.String),
                    IsRequired = true,
                    IsNullable = false,
                    Filter = FilterMetadata.Empty,
                },
            ],
        };

        var file = SchemaEmitter.Emit(BuildModel(record), DefaultOptions);

        Assert.Equal("schema.ts", file.RelativePath);
        Assert.Contains("export interface Foo {", file.Contents);
        Assert.Contains("Name: string;", file.Contents);
    }

    [Theory]
    [InlineData(true, false, "Name: string;")]
    [InlineData(true, true, "Name: string | null;")]
    [InlineData(false, false, "Name?: string;")]
    [InlineData(false, true, "Name?: string | null;")]
    public void Emits_All_Four_Nullable_Optional_Combinations(bool isRequired, bool isNullable, string expectedDecl)
    {
        var record = new RecordType
        {
            Id = new TypeId("Test.Foo"),
            Name = "Foo",
            Filter = FilterMetadata.Empty,
            SourceKind = RecordSourceKind.Record,
            Fields =
            [
                new FieldShape
                {
                    Name = "Name",
                    Type = new PrimitiveRef(PrimitiveKind.String),
                    IsRequired = isRequired,
                    IsNullable = isNullable,
                    Filter = FilterMetadata.Empty,
                },
            ],
        };

        var file = SchemaEmitter.Emit(BuildModel(record), DefaultOptions);
        Assert.Contains(expectedDecl, file.Contents);
    }

    [Fact]
    public void Emits_Defaulted_Member_As_Optional_Next_To_Required_Member()
    {
        // Contract-additive convention (#30): a DTO member appended with a C#
        // default (IsRequired = false, DefaultValue captured) must emit as
        // `member?: T` so existing consumer object literals keep type-checking.
        // That is about what a client sends (ADR 0033): in the request shape.
        var record = new RecordType
        {
            Id = new TypeId("Test.MessageSentEvent"),
            Name = "MessageSentEvent",
            Directions = TypeDirections.Sent,
            Filter = FilterMetadata.Empty,
            SourceKind = RecordSourceKind.Record,
            Fields =
            [
                new FieldShape
                {
                    Name = "MessageId",
                    Type = new PrimitiveRef(PrimitiveKind.String),
                    IsRequired = true,
                    IsNullable = false,
                    Filter = FilterMetadata.Empty,
                },
                new FieldShape
                {
                    Name = "SenderName",
                    Type = new PrimitiveRef(PrimitiveKind.String),
                    IsRequired = false,
                    IsNullable = true,
                    DefaultValue = null,
                    Filter = FilterMetadata.Empty,
                },
            ],
        };

        var file = SchemaEmitter.Emit(BuildModel(record), DefaultOptions);

        Assert.Contains("MessageId: string;", file.Contents);
        Assert.Contains("SenderName?: string | null;", file.Contents);
    }

    [Fact]
    public void Emits_Defaulted_Member_As_Present_In_A_Received_Type()
    {
        // #200, ADR 0033: the server always writes the key, so a reader has no `undefined`.
        var record = new RecordType
        {
            Id = new TypeId("Test.MessageSentEvent"),
            Name = "MessageSentEvent",
            Directions = TypeDirections.Received,
            Filter = FilterMetadata.Empty,
            SourceKind = RecordSourceKind.Record,
            Fields =
            [
                new FieldShape { Name = "SenderName", Type = new PrimitiveRef(PrimitiveKind.String), IsRequired = false, IsNullable = true, Filter = FilterMetadata.Empty },
                new FieldShape { Name = "Hint", Type = new PrimitiveRef(PrimitiveKind.String), IsRequired = true, IsNullable = true, MayBeOmittedByServer = true, Filter = FilterMetadata.Empty },
            ],
        };

        var file = SchemaEmitter.Emit(BuildModel(record), DefaultOptions);

        Assert.Contains("    SenderName: string | null;", file.Contents);
        Assert.Contains("    Hint?: string | null;", file.Contents);
        Assert.DoesNotContain("MessageSentEventInput", file.Contents);
    }

    [Fact]
    public void A_Type_Without_A_Known_Direction_Is_Taken_As_Used_In_Both()
    {
        // A model that was not extracted says nothing about directions (ADR 0033).
        var record = new RecordType
        {
            Id = new TypeId("Test.Note"),
            Name = "Note",
            Filter = FilterMetadata.Empty,
            SourceKind = RecordSourceKind.Record,
            Fields = [new FieldShape { Name = "Text", Type = new PrimitiveRef(PrimitiveKind.String), IsRequired = false, IsNullable = true, Filter = FilterMetadata.Empty }],
        };

        var file = SchemaEmitter.Emit(BuildModel(record), DefaultOptions);

        Assert.Contains("export interface Note {\n    Text: string | null;\n}", file.Contents.ReplaceLineEndings("\n"));
        Assert.Contains("export interface NoteInput {\n    Text?: string | null;\n}", file.Contents.ReplaceLineEndings("\n"));
    }

    [Fact]
    public void Emits_Generic_Interface_With_Type_Parameters()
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
                new FieldShape { Name = "Items", Type = new ListTypeRef { Element = new TypeParameterRef("T"), Shape = CollectionShape.ReadOnlyList }, IsRequired = true, Filter = FilterMetadata.Empty },
                new FieldShape { Name = "NextCursor", Type = new PrimitiveRef(PrimitiveKind.String), IsRequired = false, IsNullable = true, Filter = FilterMetadata.Empty },
            ],
        };

        var file = SchemaEmitter.Emit(BuildModel(record), DefaultOptions);

        Assert.Contains("export interface Page<T> {", file.Contents);
        Assert.Contains("Items: T[];", file.Contents);
        Assert.Contains("NextCursor?: string | null;", file.Contents);
    }

    [Fact]
    public void Emits_String_Enum_As_Union_Of_Literals()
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
                new EnumMember { Name = "OutForDelivery", IntegerValue = 3, WireName = "outForDelivery" },
                new EnumMember { Name = "Delivered", IntegerValue = 4, WireName = "delivered" },
            ],
        };

        var file = SchemaEmitter.Emit(BuildModel(enumType), DefaultOptions);

        Assert.Contains("export type Status = \"placed\" | \"outForDelivery\" | \"delivered\";", file.Contents);
    }

    [Fact]
    public void SchemaEmitter_Emits_Const_Object_For_IntegerEnumWireFormat()
    {
        var enumType = new EnumType
        {
            Id = new TypeId("Test.Priority"),
            Name = "Priority",
            Filter = FilterMetadata.Empty,
            WireFormat = new IntegerEnumWireFormat(),
            Members =
            [
                new EnumMember { Name = "Low", IntegerValue = 0, WireName = "Low" },
                new EnumMember { Name = "Medium", IntegerValue = 1, WireName = "Medium" },
                new EnumMember { Name = "High", IntegerValue = 2, WireName = "High" },
            ],
        };

        var file = SchemaEmitter.Emit(BuildModel(enumType), DefaultOptions);

        Assert.Contains("export const Priority = {", file.Contents);
        Assert.Contains("Low: 0,", file.Contents);
        Assert.Contains("export type Priority = (typeof Priority)[keyof typeof Priority];", file.Contents);
    }

    [Fact]
    public void Emits_Integer_Enum_As_Const_Object_And_Type()
    {
        var enumType = new EnumType
        {
            Id = new TypeId("Test.Status"),
            Name = "Status",
            Filter = FilterMetadata.Empty,
            WireFormat = new IntegerEnumWireFormat(),
            Members =
            [
                new EnumMember { Name = "Off", IntegerValue = 0, WireName = "Off" },
                new EnumMember { Name = "On", IntegerValue = 1, WireName = "On" },
            ],
        };

        var file = SchemaEmitter.Emit(BuildModel(enumType), DefaultOptions);

        Assert.Contains("export const Status = {", file.Contents);
        Assert.Contains("Off: 0,", file.Contents);
        Assert.Contains("On: 1,", file.Contents);
        Assert.DoesNotContain("enum Status", file.Contents);
    }

    [Fact]
    public void Emits_Polymorphic_Union_With_Discriminator_Intersection()
    {
        var union = new UnionType
        {
            Id = new TypeId("Test.PaymentMethod:union"),
            Name = "PaymentMethod",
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

        var file = SchemaEmitter.Emit(BuildModel(union), DefaultOptions);

        Assert.Contains("export type PaymentMethod =", file.Contents);
        Assert.Contains("({ type: \"card\" } & CardPayment)", file.Contents);
        Assert.Contains("({ type: \"cash\" } & CashPayment)", file.Contents);
    }

    [Fact]
    public void Skips_Polymorphic_Base_Record_When_UnionType_Shadows_It()
    {
        // The IR emits both a RecordType and a UnionType for a polymorphic
        // hierarchy. Emitting both in TypeScript yields TS2300 (duplicate
        // identifier). The base record must be skipped.
        var baseRecord = new RecordType
        {
            Id = new TypeId("Test.Payment"),
            Name = "Payment",
            Filter = FilterMetadata.Empty,
            SourceKind = RecordSourceKind.Record,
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
        var union = new UnionType
        {
            Id = new TypeId("Test.Payment:union"),
            Name = "Payment",
            Filter = FilterMetadata.Empty,
            Discriminator = new DiscriminatorStrategy
            {
                PropertyName = "type",
                Mapping = new Dictionary<string, TypeId>(StringComparer.Ordinal) { ["card"] = new TypeId("Test.CardPayment") },
            },
            Variants = [new UnionVariant { Discriminator = "card", Target = new TypeId("Test.CardPayment") }],
        };

        var file = SchemaEmitter.Emit(BuildModel(baseRecord, cardRecord, union), DefaultOptions);

        // The union type is emitted.
        Assert.Contains("export type Payment =", file.Contents);
        // The empty base-record interface is NOT.
        Assert.DoesNotContain("export interface Payment ", file.Contents);
        Assert.DoesNotContain("export interface Payment\n", file.Contents);
        Assert.DoesNotContain("export interface Payment{", file.Contents);
        // Variants are still emitted as their own interfaces.
        Assert.Contains("export interface CardPayment {", file.Contents);
    }

    // I40 — TDD: a polymorphic union variant must inherit fields declared on its base record
    // (issue #40 / a consumer's `JobCommand(JobId)` -> `PrintCommand(JobId, Message)`).
    // Unlike the dotnet target this compiles either way (TS is structurally typed) — the bug
    // is silent wire-contract data loss, not a build failure.

    [Fact]
    public void Variant_Interface_Includes_Base_Records_Own_Fields()
    {
        var baseRecord = new RecordType
        {
            Id = new TypeId("Test.JobCommand"),
            Name = "JobCommand",
            Filter = FilterMetadata.Empty,
            SourceKind = RecordSourceKind.Record,
            Fields = [new FieldShape { Name = "JobId", Type = new PrimitiveRef(PrimitiveKind.Guid), IsRequired = true, Filter = FilterMetadata.Empty }],
        };
        var printRecord = new RecordType
        {
            Id = new TypeId("Test.PrintCommand"),
            Name = "PrintCommand",
            Filter = FilterMetadata.Empty,
            SourceKind = RecordSourceKind.Record,
            // Extraction only reports PrintCommand's *own* member, same as the dotnet target.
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

        var file = SchemaEmitter.Emit(BuildModel(baseRecord, printRecord, union), DefaultOptions);

        Assert.Contains("export interface PrintCommand {", file.Contents);
        // The inherited field must be present — this is what was silently dropped.
        Assert.Contains("JobId: string;", file.Contents);
        Assert.Contains("Message: string;", file.Contents);

        // The discriminated-union intersection therefore carries the inherited field too,
        // since it intersects the discriminator with the (now-complete) variant interface.
        Assert.Contains("({ type: \"print\" } & PrintCommand)", file.Contents);
    }

    // #92 — plain (non-polymorphic) inheritance: a derived record's own Fields only hold its
    // own members, so the base chain's fields must be merged in, exactly as for union variants.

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
    public void Plain_Derived_Interface_Includes_Base_Fields()
    {
        // The base is named by a position itself, so it has a direction and an interface.
        var baseDto = PlainRecord("BaseDto", null, ("BaseId", PrimitiveKind.Int32)) with { Directions = TypeDirections.Received };
        var derivedDto = PlainRecord("DerivedDto", "BaseDto", ("Extra", PrimitiveKind.Boolean));

        var file = SchemaEmitter.Emit(BuildModel(baseDto, derivedDto), DefaultOptions);

        var derivedBlock = file.Contents[file.Contents.IndexOf("export interface DerivedDto {", StringComparison.Ordinal)..];
        Assert.Contains("BaseId: number;", derivedBlock);
        Assert.Contains("Extra: boolean;", derivedBlock);
        Assert.Contains("export interface BaseDto {", file.Contents);
    }

    [Fact]
    public void A_Record_That_Is_Only_A_Base_Has_No_Interface_Of_Its_Own()
    {
        // ADR 0033: no direction and a record derived from it. Its fields are flattened into
        // that record, and nothing emitted names it.
        var baseDto = PlainRecord("BaseDto", null, ("BaseId", PrimitiveKind.Int32));
        var derivedDto = PlainRecord("DerivedDto", "BaseDto", ("Extra", PrimitiveKind.Boolean)) with { Directions = TypeDirections.Sent };

        var file = SchemaEmitter.Emit(BuildModel(baseDto, derivedDto), DefaultOptions);

        Assert.Contains("export interface DerivedDto {\n    BaseId: number;\n    Extra: boolean;\n}", file.Contents.ReplaceLineEndings("\n"));
        Assert.DoesNotContain("BaseDto {", file.Contents);
    }

    [Fact]
    public void A_Field_A_Derived_Record_Redeclares_Stands_In_For_The_Base_Field_In_Its_Place()
    {
        // ADR 0033: the server reads `BaseId` for the derived record and not for the base.
        var baseDto = PlainRecord("BaseDto", null, ("BaseId", PrimitiveKind.Int32), ("Label", PrimitiveKind.String));
        baseDto = baseDto with { Fields = [baseDto.Fields[0] with { IsReadByServer = false }, baseDto.Fields[1]] };
        var derivedDto = PlainRecord("DerivedDto", "BaseDto", ("BaseId", PrimitiveKind.Int32), ("Extra", PrimitiveKind.Boolean)) with { Directions = TypeDirections.Sent };

        var file = SchemaEmitter.Emit(BuildModel(baseDto, derivedDto), DefaultOptions);

        Assert.Contains(
            "export interface DerivedDto {\n    BaseId: number;\n    Label: string;\n    Extra: boolean;\n}",
            file.Contents.ReplaceLineEndings("\n"));
    }

    [Fact]
    public void Plain_Two_Level_Inheritance_Flattens_The_Whole_Chain()
    {
        var root = PlainRecord("RootDto", null, ("RootId", PrimitiveKind.Int32));
        var middle = PlainRecord("MiddleDto", "RootDto", ("MiddleName", PrimitiveKind.String));
        var leaf = PlainRecord("LeafDto", "MiddleDto", ("LeafFlag", PrimitiveKind.Boolean));

        var file = SchemaEmitter.Emit(BuildModel(root, middle, leaf), DefaultOptions);

        var leafBlock = file.Contents[file.Contents.IndexOf("export interface LeafDto {", StringComparison.Ordinal)..];
        Assert.Contains("RootId: number;", leafBlock);
        Assert.Contains("MiddleName: string;", leafBlock);
        Assert.Contains("LeafFlag: boolean;", leafBlock);
    }

    // #43 / ADR 0016 — additional properties render as an index signature, inherited by
    // derived interfaces (their fields are flattened, so the signature is repeated there).

    private static (RecordType Problem, RecordType Validation) ProblemRecords()
    {
        static FieldShape Optional(string name, string wire, PrimitiveKind kind) => new()
        {
            Name = name,
            WireName = wire,
            Type = new PrimitiveRef(kind),
            IsRequired = false,
            IsNullable = true,
            // As the catalog of well-known types has it: the server leaves out a null member (ADR 0033).
            MayBeOmittedByServer = true,
            Filter = FilterMetadata.Empty,
        };

        var problem = new RecordType
        {
            Id = new TypeId("Microsoft.AspNetCore.Mvc.ProblemDetails"),
            Name = "ProblemDetails",
            Directions = TypeDirections.Received,
            Filter = FilterMetadata.Empty,
            SourceKind = RecordSourceKind.Class,
            Fields = [Optional("Title", "title", PrimitiveKind.String), Optional("Status", "status", PrimitiveKind.Int32)],
            AdditionalProperties = new AdditionalProperties { ValueType = new PrimitiveRef(PrimitiveKind.Object), MemberName = "Extensions" },
        };
        var validation = new RecordType
        {
            Id = new TypeId("Microsoft.AspNetCore.Http.HttpValidationProblemDetails"),
            Name = "HttpValidationProblemDetails",
            Directions = TypeDirections.Received,
            Filter = FilterMetadata.Empty,
            SourceKind = RecordSourceKind.Class,
            BaseType = problem.Id,
            Fields =
            [
                new FieldShape
                {
                    Name = "Errors",
                    WireName = "errors",
                    IsRequired = true,
                    Filter = FilterMetadata.Empty,
                    Type = new MapTypeRef
                    {
                        Key = new PrimitiveRef(PrimitiveKind.String),
                        Value = new ArrayTypeRef { Element = new PrimitiveRef(PrimitiveKind.String) },
                    },
                },
            ],
        };
        return (problem, validation);
    }

    [Fact]
    public void Additional_Properties_Render_As_Index_Signature()
    {
        var (problem, _) = ProblemRecords();

        var file = SchemaEmitter.Emit(BuildModel(problem), DefaultOptions);

        Assert.Contains("""
            export interface ProblemDetails {
                title?: string | null;
                status?: number | null;
                [key: string]: unknown;
            }
            """.ReplaceLineEndings("\n"), file.Contents.ReplaceLineEndings("\n"));
    }

    [Fact]
    public void Derived_Interface_Inherits_The_Index_Signature()
    {
        var (problem, validation) = ProblemRecords();

        var file = SchemaEmitter.Emit(BuildModel(problem, validation), DefaultOptions);

        Assert.Contains("""
            export interface HttpValidationProblemDetails {
                title?: string | null;
                status?: number | null;
                errors: { [key: string]: string[] };
                [key: string]: unknown;
            }
            """.ReplaceLineEndings("\n"), file.Contents.ReplaceLineEndings("\n"));
    }

    [Fact]
    public void Variant_Interface_With_Zero_Field_Base_Is_Unaffected()
    {
        var baseRecord = new RecordType
        {
            Id = new TypeId("Test.BlockContent"),
            Name = "BlockContent",
            Filter = FilterMetadata.Empty,
            SourceKind = RecordSourceKind.Record,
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

        var file = SchemaEmitter.Emit(BuildModel(baseRecord, variantRecord, union), DefaultOptions);

        Assert.Contains("export interface ImageContent {\n    ImagePath: string;\n}", file.Contents.Replace("\r\n", "\n"));
    }

    [Fact]
    public void Emits_Banner_When_Option_Is_Enabled()
    {
        var file = SchemaEmitter.Emit(
            BuildModel(),
            new GeneratorOptions
            {
                IrVersion = "1.2.3",
                GeneratorVersion = "9.9.9",
                EmitBanner = true,
            });

        Assert.Contains("Generated by SignWeave 9.9.9", file.Contents);
        Assert.Contains("IR 1.2.3", file.Contents);
    }

    [Fact]
    public void Skips_Banner_When_Option_Is_Disabled()
    {
        var file = SchemaEmitter.Emit(BuildModel(), DefaultOptions);
        Assert.DoesNotContain("Generated by SignWeave", file.Contents);
    }

    /// <summary>
    /// P3: A DTO field whose type lives in an external assembly and has no
    /// primitive/BCL mapping must render as <c>unknown</c> in the generated
    /// TypeScript, not as a bare dangling reference (tsc TS2304/TS2552).
    /// Owned types present in <c>model.Types</c> must still emit unchanged.
    /// </summary>
    [Fact]
    public void ExternalUnmappedType_EmitsUnknown_AndOwnedTypeEmitsUnchanged()
    {
        // Owned type with a plain string field — must emit as-is.
        var orderDto = new RecordType
        {
            Id = new TypeId("Test.OrderDto"),
            Name = "OrderDto",
            Filter = FilterMetadata.Empty,
            SourceKind = RecordSourceKind.Class,
            Fields =
            [
                new FieldShape
                {
                    Name = "Name",
                    Type = new PrimitiveRef(PrimitiveKind.String),
                    IsRequired = true,
                    Filter = FilterMetadata.Empty,
                },
            ],
        };

        // DTO with a field typed as an external assembly type (System.Text.Json.JsonElement).
        // The TypeId is NOT present in model.Types → must fall back to unknown.
        var orderLogDto = new RecordType
        {
            Id = new TypeId("Test.OrderLogDto"),
            Name = "OrderLogDto",
            Filter = FilterMetadata.Empty,
            SourceKind = RecordSourceKind.Class,
            Fields =
            [
                new FieldShape
                {
                    Name = "Details",
                    Type = new NamedTypeRef { Target = new TypeId("System.Text.Json.JsonElement") },
                    IsRequired = false,
                    Filter = FilterMetadata.Empty,
                },
            ],
        };

        // model.Types contains only the two owned records; JsonElement is absent.
        var file = SchemaEmitter.Emit(BuildModel(orderDto, orderLogDto), DefaultOptions);

        // Owned type emits its interface correctly.
        Assert.Contains("export interface OrderDto {", file.Contents);
        Assert.Contains("Name: string;", file.Contents);

        // DTO with external-typed field: interface still emits, but the field type is unknown.
        Assert.Contains("export interface OrderLogDto {", file.Contents);
        Assert.Contains("Details?: unknown;", file.Contents);

        // No dangling bare reference to the external type name.
        Assert.DoesNotContain("JsonElement", file.Contents);
    }

    [Fact]
    public void Emits_Deprecated_JsDoc_On_Obsolete_Record_Merging_With_Summary()
    {
        var deprecated = new RecordType
        {
            Id = new TypeId("Test.OldDto"),
            Name = "OldDto",
            XmlDoc = "Legacy shape.",
            Obsolete = new Obsolescence { Message = "Use NewDto instead." },
            Fields = [],
            SourceKind = RecordSourceKind.Record,
            Filter = FilterMetadata.Empty,
        };
        var bare = new RecordType
        {
            Id = new TypeId("Test.GoneDto"),
            Name = "GoneDto",
            Obsolete = new Obsolescence(),   // bare [Obsolete] — tag without message
            Fields = [],
            SourceKind = RecordSourceKind.Record,
            Filter = FilterMetadata.Empty,
        };

        var file = SchemaEmitter.Emit(BuildModel(deprecated, bare), DefaultOptions);
        var normalized = file.Contents.Replace("\r\n", "\n");

        var expected =
            "/**\n" +
            " * Legacy shape.\n" +
            " * @deprecated Use NewDto instead.\n" +
            " */\n" +
            "export interface OldDto {";
        Assert.Contains(expected, normalized);
        Assert.Contains("/** @deprecated */\nexport interface GoneDto {", normalized);
    }
}
