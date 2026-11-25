using SignWeave.Config;
using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #233: <c>JsonStringEnumConverter&lt;T&gt;</c> added to the options makes <c>T</c>, and no
/// other enum, a string enum with the converter's naming policy. What the serializer does with
/// such options is pinned by <c>EnumConverterOptionsPremiseTests</c> in the .NET generator's tests.
/// </summary>
public sealed class GenericEnumConverterTests
{
    private static ExtractionResult Extract(string registration, SignWeaveConfig? config = null)
    {
        var compilation = CompilationFixture.Build($$"""
            using System.Text.Json;
            using System.Text.Json.Serialization;
            using Microsoft.AspNetCore.Http;
            using Microsoft.AspNetCore.Http.HttpResults;
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.AspNetCore.SignalR;
            using Microsoft.Extensions.DependencyInjection;

            namespace Test;

            public enum Priority { VeryLow, High }
            public enum Colour { DarkRed, Green }
            [JsonConverter(typeof(JsonStringEnumConverter))] public enum Shade { PaleBlue }
            public enum Channel { [JsonStringEnumMemberName("e-mail")] Email, TextMessage }

            public sealed record Job(
                Priority Priority,
                Colour Colour,
                Shade Shade,
                Channel Channel,
                [property: JsonConverter(typeof(JsonStringEnumConverter))] Priority AsWritten,
                [property: JsonConverter(typeof(JsonNumberEnumConverter<Priority>))] Priority AsNumber);

            public sealed class ShoutingPolicy : JsonNamingPolicy
            {
                public override string ConvertName(string name) => name.ToUpperInvariant();
            }

            public static class Json
            {
                public static void Configure(JsonSerializerOptions o) => o.Converters.Add(new JsonStringEnumConverter<Priority>(JsonNamingPolicy.CamelCase));
            }

            public static class Startup
            {
                public static void Register(IServiceCollection services)
                {
                    {{registration}}
                }
            }

            [ApiController, Route("jobs")]
            public sealed class JobsController : ControllerBase
            {
                [HttpGet("classic")] public ActionResult<Job> Classic() => default!;
                [HttpGet("typed")] public Ok<Job> Typed() => default!;
            }
            """);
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

    /// <summary>A registration that adds the converters to the MVC options and, the same way, to the HTTP JSON options.</summary>
    private static string Both(string converters)
    {
        var mvc = string.Join(" ", converters.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(c => $"o.JsonSerializerOptions.Converters.Add({c});"));
        var http = mvc.Replace("o.JsonSerializerOptions", "o.SerializerOptions", StringComparison.Ordinal);
        return $"services.AddControllers().AddJsonOptions(o => {{ {mvc} }});\nservices.ConfigureHttpJsonOptions(o => {{ {http} }});";
    }

    private static EnumType Enum(ExtractionResult result, string name)
        => Assert.IsType<EnumType>(result.Model.Types.Single(t => t.Id.Value == $"Test.{name}"));

    private static string[] Names(ExtractionResult result, string name) => Enum(result, name).Members.Select(m => m.WireName).ToArray();

    [Theory]
    [InlineData("new JsonStringEnumConverter<Priority>()", NamingConvention.AsWritten, "VeryLow")]
    [InlineData("new JsonStringEnumConverter<Priority>(null)", NamingConvention.AsWritten, "VeryLow")]
    [InlineData("new JsonStringEnumConverter<Priority>(JsonNamingPolicy.CamelCase)", NamingConvention.CamelCase, "veryLow")]
    [InlineData("new JsonStringEnumConverter<Priority>(JsonNamingPolicy.SnakeCaseLower, false)", NamingConvention.SnakeCase, "very_low")]
    [InlineData("new JsonStringEnumConverter<Priority>(allowIntegerValues: false, namingPolicy: JsonNamingPolicy.KebabCaseUpper)", NamingConvention.ScreamingKebabCase, "VERY-LOW")]
    [InlineData("new System.Text.Json.Serialization.JsonStringEnumConverter<Test.Priority>(JsonNamingPolicy.CamelCase)", NamingConvention.CamelCase, "veryLow")]
    public void The_Generic_Converter_Makes_Its_Enum_A_String_Enum_With_Its_Policy(string converter, NamingConvention naming, string first)
    {
        var result = Extract(Both(converter));

        Assert.Equal(new StringEnumWireFormat(naming), Enum(result, "Priority").WireFormat);
        Assert.Equal(first, Names(result, "Priority")[0]);
        Assert.DoesNotContain(result.Diagnostics, d => d.Code is "SW1002" or "SW1003");
    }

    [Fact]
    public void No_Other_Enum_Becomes_A_String()
    {
        var result = Extract(Both("new JsonStringEnumConverter<Priority>(JsonNamingPolicy.CamelCase)"));

        Assert.IsType<IntegerEnumWireFormat>(Enum(result, "Colour").WireFormat);
        Assert.IsType<IntegerEnumWireFormat>(Enum(result, "Channel").WireFormat);
        // An enum with a converter of its own keeps that.
        Assert.Equal(new StringEnumWireFormat(NamingConvention.AsWritten), Enum(result, "Shade").WireFormat);
        // The options as a whole convert no enum: a .NET client's options get no converter for all of them.
        Assert.False(result.Model.Serialization.Rest.StringEnumsEnabled);
    }

    [Fact]
    public void Each_Enum_Has_The_Policy_Of_Its_Own_Converter()
    {
        var result = Extract(Both("new JsonStringEnumConverter<Priority>(JsonNamingPolicy.CamelCase); new JsonStringEnumConverter<Colour>(JsonNamingPolicy.SnakeCaseUpper)"));

        Assert.Equal(["veryLow", "high"], Names(result, "Priority"));
        Assert.Equal(["DARK_RED", "GREEN"], Names(result, "Colour"));
    }

    [Fact]
    public void Of_Two_Converters_For_One_Enum_The_First_Added_Decides()
    {
        var result = Extract(Both("new JsonStringEnumConverter<Priority>(JsonNamingPolicy.CamelCase); new JsonStringEnumConverter<Priority>(JsonNamingPolicy.SnakeCaseLower)"));

        Assert.Equal(["veryLow", "high"], Names(result, "Priority"));
    }

    [Fact]
    public void Before_The_Converter_For_Every_Enum_It_Decides_For_Its_Enum()
    {
        var result = Extract(Both("new JsonStringEnumConverter<Priority>(JsonNamingPolicy.SnakeCaseLower); new JsonStringEnumConverter(JsonNamingPolicy.CamelCase)"));

        Assert.Equal(["very_low", "high"], Names(result, "Priority"));
        Assert.Equal(["darkRed", "green"], Names(result, "Colour"));
        Assert.True(result.Model.Serialization.Rest.StringEnumsEnabled);
        Assert.Equal(NamingConvention.CamelCase, result.Model.Serialization.Rest.DefaultEnumNaming);
    }

    [Fact]
    public void Behind_The_Converter_For_Every_Enum_It_Is_Never_Asked()
    {
        var result = Extract(Both("new JsonStringEnumConverter(JsonNamingPolicy.CamelCase); new JsonStringEnumConverter<Priority>(JsonNamingPolicy.SnakeCaseLower)"));

        Assert.Equal(["veryLow", "high"], Names(result, "Priority"));
        Assert.Equal(["darkRed", "green"], Names(result, "Colour"));
    }

    [Fact]
    public void It_Wins_Over_A_Converter_On_The_Enum_And_Loses_To_One_On_A_Property()
    {
        var result = Extract(Both("new JsonStringEnumConverter<Priority>(JsonNamingPolicy.SnakeCaseLower); new JsonStringEnumConverter<Shade>(JsonNamingPolicy.SnakeCaseLower)"));

        Assert.Equal(["pale_blue"], Names(result, "Shade"));
        var job = Assert.IsType<RecordType>(result.Model.Types.Single(t => t.Id.Value == "Test.Job"));
        Assert.Null(job.Fields.Single(f => f.Name == "Priority").EnumWireFormat);
        Assert.Equal(new StringEnumWireFormat(NamingConvention.AsWritten), job.Fields.Single(f => f.Name == "AsWritten").EnumWireFormat);
        Assert.IsType<IntegerEnumWireFormat>(job.Fields.Single(f => f.Name == "AsNumber").EnumWireFormat);
    }

    [Fact]
    public void An_Explicit_Member_Name_Wins_Over_Its_Policy()
    {
        var result = Extract(Both("new JsonStringEnumConverter<Channel>(JsonNamingPolicy.SnakeCaseLower)"));

        Assert.Equal(["e-mail", "text_message"], Names(result, "Channel"));
    }

    [Fact]
    public void It_Is_Read_From_A_Helper_The_Lambda_Calls()
    {
        var result = Extract("services.AddControllers().AddJsonOptions(o => Json.Configure(o.JsonSerializerOptions));\nservices.ConfigureHttpJsonOptions(o => Json.Configure(o.SerializerOptions));");

        Assert.Equal(["veryLow", "high"], Names(result, "Priority"));
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SW1002");
    }

    [Fact]
    public void A_Converter_Added_To_Other_Options_Says_Nothing()
    {
        var result = Extract("""
            services.AddControllers().AddJsonOptions(o =>
            {
                var other = new JsonSerializerOptions();
                other.Converters.Add(new JsonStringEnumConverter<Priority>());
            });
            """);

        Assert.IsType<IntegerEnumWireFormat>(Enum(result, "Priority").WireFormat);
    }

    [Fact]
    public void The_Http_Json_Options_Without_It_Are_Reported_As_Different()
    {
        var result = Extract("services.AddControllers().AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter<Priority>(JsonNamingPolicy.CamelCase)));");

        var warning = Assert.Single(result.Diagnostics, d => d.Code == "SW1002");
        Assert.Contains("Jobs.Typed", warning.Message);
        Assert.Contains("enums are numbers, Test.Priority strings (CamelCase) via AddJsonOptions but numbers via the HTTP JSON options", warning.Message);
    }

    [Fact]
    public void The_Http_Json_Options_With_Another_Policy_For_It_Are_Reported_As_Different()
    {
        var result = Extract("""
            services.AddControllers().AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter<Priority>(JsonNamingPolicy.CamelCase)));
            services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter<Priority>()));
            """);

        var warning = Assert.Single(result.Diagnostics, d => d.Code == "SW1002");
        Assert.Contains("Test.Priority strings (CamelCase) via AddJsonOptions but numbers, Test.Priority strings (AsWritten) via the HTTP JSON options", warning.Message);
    }

    [Fact]
    public void The_Same_Wire_Format_Reached_In_Two_Ways_Is_No_Difference()
    {
        // For every enum of the backend the generic converters say what the general one says.
        var result = Extract("""
            services.AddControllers().AddJsonOptions(o =>
            {
                o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter<Priority>(JsonNamingPolicy.CamelCase));
                o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
            });
            services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase)));
            """);

        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SW1002");
    }

    [Fact]
    public void The_EnumNaming_Override_Replaces_What_Is_Detected()
    {
        var config = new SignWeaveConfig { Serialization = new SerializationOverride { Rest = new SurfaceOverride { EnumNaming = "kebab-case" } } };

        var result = Extract(Both("new JsonStringEnumConverter<Priority>(JsonNamingPolicy.SnakeCaseLower)"), config);

        Assert.Equal(["very-low", "high"], Names(result, "Priority"));
        Assert.Equal(["dark-red", "green"], Names(result, "Colour"));
    }

    [Theory]
    [InlineData("new ShoutingPolicy()")]
    [InlineData("Pick()")]
    public void A_Policy_That_Cannot_Be_Evaluated_Is_Reported_For_The_Enum_And_Taken_As_Written(string policy)
    {
        var result = Extract($$"""
            services.AddControllers().AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter<Priority>({{policy}})));
            static JsonNamingPolicy Pick() => JsonNamingPolicy.CamelCase;
            """);

        Assert.Equal(new StringEnumWireFormat(NamingConvention.AsWritten), Enum(result, "Priority").WireFormat);
        var warning = Assert.Single(result.Diagnostics, d => d.Code == "SW1003");
        Assert.Equal("Test.Priority", warning.Subject);
        Assert.Contains($"'{policy}'", warning.Message);
        Assert.Contains("[JsonStringEnumMemberName]", warning.Message);
        // The key that forces every enum to a string is not the remedy for one enum.
        Assert.DoesNotContain("serialization.rest.enumNaming", warning.Message);
    }

    [Fact]
    public void The_Protocol_Options_Of_SignalR_Do_Not_Type_The_Enum()
    {
        // Hub payloads are typed with the REST settings (#62); what AddJsonProtocol registers
        // is read and applied to nothing, as for the converter for every enum.
        var result = Extract("""
            services.AddControllers();
            services.AddSignalR().AddJsonProtocol(o => o.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter<Priority>(JsonNamingPolicy.CamelCase)));
            """);

        Assert.IsType<IntegerEnumWireFormat>(Enum(result, "Priority").WireFormat);
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SW1003");
    }
}
