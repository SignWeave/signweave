using SignWeave.Config;
using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #117, ADR 0023: System.Text.Json picks an enum's wire format from, in order, a property-level
/// [JsonConverter], a converter in the options, a type-level [JsonConverter]; and
/// [JsonStringEnumMemberName] overrides a member's name whenever the string format applies.
/// </summary>
public sealed class EnumConverterTests
{
    private const string Source = """
        using System.Text.Json;
        using System.Text.Json.Serialization;
        using Microsoft.AspNetCore.Mvc;
        namespace Test;

        [JsonConverter(typeof(JsonStringEnumConverter))] public enum OrderStatus { Open, Shipped }
        [JsonConverter(typeof(JsonStringEnumConverter<Size>))] public enum Size { Small, Large }
        [JsonConverter(typeof(JsonNumberEnumConverter<Level>))] public enum Level { Low, High }
        public enum Priority { Low, High }
        public enum Channel { [JsonStringEnumMemberName("e-mail")] Email, Sms }
        [JsonConverter(typeof(CamelEnumConverter))] public enum Mood { HappyDays, SadDays }
        [JsonConverter(typeof(OpaqueEnumConverter))] public enum Shade { DarkRed }

        public sealed class CamelEnumConverter : JsonStringEnumConverter
        {
            public CamelEnumConverter() : base(JsonNamingPolicy.CamelCase) { }
        }
        public sealed class OpaqueEnumConverter : JsonStringEnumConverter
        {
            public OpaqueEnumConverter() : base(Policy()) { }
            private static JsonNamingPolicy Policy() => JsonNamingPolicy.KebabCaseLower;
        }

        public sealed record OrderDto(
            int Id,
            OrderStatus Status,
            Size Size,
            Level Level,
            Mood Mood,
            Shade Shade,
            Channel PlainChannel,
            [property: JsonConverter(typeof(JsonStringEnumConverter<Priority>))] Priority Priority,
            [property: JsonConverter(typeof(JsonStringEnumConverter))] Channel Channel,
            [property: JsonConverter(typeof(JsonNumberEnumConverter<OrderStatus>))] OrderStatus StatusCode,
            [property: JsonConverter(typeof(JsonStringEnumConverter<Priority>))] Priority? MaybePriority);

        [ApiController, Route("o")]
        public sealed class OrdersController : ControllerBase
        {
            [HttpGet] public ActionResult<OrderDto> Get() => default!;
        }
        """;

    private static ExtractionResult Extract(SignWeaveConfig? config = null)
    {
        var compilation = CompilationFixture.Build(Source);
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));
        return SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Test",
            Target = "typescript",
            Config = config,
        });
    }

    private static EnumType Enum(ExtractionResult result, string name)
        => Assert.IsType<EnumType>(result.Model.Types.Single(t => t.Id.Value == $"Test.{name}"));

    private static FieldShape Field(ExtractionResult result, string name)
        => Assert.IsType<RecordType>(result.Model.Types.Single(t => t.Id.Value == "Test.OrderDto")).Fields.Single(f => f.Name == name);

    [Fact]
    public void Type_Level_Converters_Decide_When_The_Options_Have_No_Enum_Converter()
    {
        var result = Extract();

        Assert.Equal(new StringEnumWireFormat(NamingConvention.AsWritten), Enum(result, "OrderStatus").WireFormat);
        Assert.Equal(["Open", "Shipped"], Enum(result, "OrderStatus").Members.Select(m => m.WireName));
        Assert.Equal(new StringEnumWireFormat(NamingConvention.AsWritten), Enum(result, "Size").WireFormat);
        Assert.IsType<IntegerEnumWireFormat>(Enum(result, "Level").WireFormat);
        Assert.IsType<IntegerEnumWireFormat>(Enum(result, "Priority").WireFormat);
    }

    [Fact]
    public void A_Converter_Subclass_Passes_Its_Naming_Policy()
    {
        var result = Extract();

        Assert.Equal(new StringEnumWireFormat(NamingConvention.CamelCase), Enum(result, "Mood").WireFormat);
        Assert.Equal(["happyDays", "sadDays"], Enum(result, "Mood").Members.Select(m => m.WireName));
    }

    [Fact]
    public void A_Subclass_Whose_Naming_Cannot_Be_Read_Is_Taken_As_Written_And_Reported()
    {
        var result = Extract();

        Assert.Equal(new StringEnumWireFormat(NamingConvention.AsWritten), Enum(result, "Shade").WireFormat);
        var warning = Assert.Single(result.Diagnostics, d => d.Code == "SW4003");
        Assert.Equal("Test.Shade", warning.Subject);
        Assert.Contains("OpaqueEnumConverter", warning.Message);
    }

    [Fact]
    public void Member_Names_Override_The_Name_Only_For_The_String_Format()
    {
        var result = Extract();

        var email = Enum(result, "Channel").Members.Single(m => m.Name == "Email");
        Assert.Equal("e-mail", email.ExplicitWireName);
        Assert.Equal("Email", email.WireName); // Channel itself is numeric here
    }

    [Fact]
    public void Property_Level_Converters_Override_The_Enum_At_That_Use_Site()
    {
        var result = Extract();

        Assert.Equal(new StringEnumWireFormat(NamingConvention.AsWritten), Field(result, "Priority").EnumWireFormat);
        Assert.Equal(new StringEnumWireFormat(NamingConvention.AsWritten), Field(result, "Channel").EnumWireFormat);
        Assert.IsType<IntegerEnumWireFormat>(Field(result, "StatusCode").EnumWireFormat);
        Assert.Equal(new StringEnumWireFormat(NamingConvention.AsWritten), Field(result, "MaybePriority").EnumWireFormat);
        Assert.Null(Field(result, "PlainChannel").EnumWireFormat);
        Assert.Null(Field(result, "Status").EnumWireFormat);
    }

    [Fact]
    public void An_Options_Converter_Beats_Type_Level_Attributes_And_Member_Names_Beat_Its_Policy()
    {
        // enumNaming forces string enums with that policy, like a converter in the options.
        var config = new SignWeaveConfig { Serialization = new SerializationOverride { Rest = new SurfaceOverride { EnumNaming = "camelCase" } } };

        var result = Extract(config);

        Assert.Equal(new StringEnumWireFormat(NamingConvention.CamelCase), Enum(result, "OrderStatus").WireFormat);
        Assert.Equal(new StringEnumWireFormat(NamingConvention.CamelCase), Enum(result, "Level").WireFormat);
        Assert.Equal(["e-mail", "sms"], Enum(result, "Channel").Members.Select(m => m.WireName));
    }

    [Fact]
    public void A_Flags_Enum_Is_Marked_As_One()
    {
        // #211: a combination of flags is the number of no member, which an adapter that types
        // an integer enum by its members' numbers has to know.
        var compilation = CompilationFixture.Build("""
            using System;
            using Microsoft.AspNetCore.Mvc;
            namespace Test;

            [Flags] public enum Access { None = 0, Read = 1, Write = 2 }
            public enum Priority { Low, High }
            public sealed record Job(Access Access, Priority Priority);

            [ApiController, Route("j")]
            public sealed class JobsController : ControllerBase
            {
                [HttpGet] public ActionResult<Job> Get() => default!;
            }
            """);
        var result = SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Test",
            Target = "typescript",
        });

        Assert.True(Enum(result, "Access").IsFlags);
        Assert.False(Enum(result, "Priority").IsFlags);
    }
}
