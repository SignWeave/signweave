using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #233: the ways a backend registers an enum converter in its JSON options, beyond
/// <c>Converters.Add(new …)</c> in <c>AddJsonOptions</c>: <c>Insert</c>,
/// <c>Configure&lt;JsonOptions&gt;</c>, a generic helper, a converter that is not created in the
/// call, a source-generation context. Each is read, or reported; none is passed over in
/// silence, which typed an enum as a number that the server writes as a name. The order follows
/// the serializer: the first converter in the list that takes the enum converts it.
/// </summary>
public sealed class EnumConverterRegistrationTests
{
    private static ExtractionResult Extract(string registration)
    {
        var compilation = CompilationFixture.Build($$"""
            using System;
            using System.Text.Json;
            using System.Text.Json.Serialization;
            using System.Text.Json.Serialization.Metadata;
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.Extensions.DependencyInjection;

            namespace Test;

            public enum Priority { VeryLow, High }
            public enum Colour { DarkRed, Green }

            public sealed record Job(Priority Priority, Colour Colour);

            public static class Json
            {
                public static readonly JsonStringEnumConverter Shared = new(JsonNamingPolicy.CamelCase);

                public static void General(JsonSerializerOptions o) => o.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));

                public static void AddEnum<T>(JsonSerializerOptions o) where T : struct, Enum
                    => o.Converters.Add(new JsonStringEnumConverter<T>(JsonNamingPolicy.SnakeCaseLower));

                public static JsonSerializerOptions WithEnum<T>(this JsonSerializerOptions o) where T : struct, Enum
                {
                    o.Converters.Add(new JsonStringEnumConverter<T>(JsonNamingPolicy.SnakeCaseLower));
                    return o;
                }
            }

            public sealed class CamelConverter : JsonStringEnumConverter
            {
                public CamelConverter() : base(JsonNamingPolicy.CamelCase) { }
            }

            public static class Registry<T> where T : struct, Enum
            {
                public static void Add(JsonSerializerOptions o) => o.Converters.Add(new JsonStringEnumConverter<T>());
            }

            public sealed class StringsContext : JsonSerializerContext
            {
                public static readonly StringsContext Default = new();
                private StringsContext() : base(null) { }
                protected override JsonSerializerOptions? GeneratedSerializerOptions => null;
                public override JsonTypeInfo? GetTypeInfo(Type type) => null;
            }

            [JsonSourceGenerationOptions(UseStringEnumConverter = true)]
            public sealed class StringEnumsContext : JsonSerializerContext
            {
                public static readonly StringEnumsContext Default = new();
                private StringEnumsContext() : base(null) { }
                protected override JsonSerializerOptions? GeneratedSerializerOptions => null;
                public override JsonTypeInfo? GetTypeInfo(Type type) => null;
            }

            public static class Startup
            {
                public static void Register(IServiceCollection services, int position)
                {
                    {{registration}}
                }
            }

            [ApiController, Route("jobs")]
            public sealed class JobsController : ControllerBase
            {
                [HttpGet] public ActionResult<Job> Get() => default!;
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
        });
    }

    private const string General = "new JsonStringEnumConverter(JsonNamingPolicy.CamelCase)";
    private const string ForPriority = "new JsonStringEnumConverter<Priority>(JsonNamingPolicy.SnakeCaseLower)";

    /// <summary>The statements, with <c>c</c> for the converters, in the lambda of <c>AddJsonOptions</c>.</summary>
    private static ExtractionResult Options(string statements)
        => Extract($$"""services.AddControllers().AddJsonOptions(o => { var c = o.JsonSerializerOptions.Converters; {{statements}} });""");

    /// <summary>The wire names of the two enums, or <c>numbers</c>: <c>very_low|high darkRed|green</c>.</summary>
    private static string Wire(ExtractionResult result)
        => string.Join(" ", new[] { "Priority", "Colour" }.Select(name =>
        {
            var type = Assert.IsType<EnumType>(result.Model.Types.Single(t => t.Id.Value == "Test." + name));
            return type.WireFormat is StringEnumWireFormat ? string.Join("|", type.Members.Select(m => m.WireName)) : "numbers";
        }));

    private static string[] Codes(ExtractionResult result) => result.Diagnostics.Select(d => d.Code).Where(c => c.StartsWith("SW1", StringComparison.Ordinal)).ToArray();

    [Theory]
    // Add appends.
    [InlineData($"c.Add({General}); c.Add({ForPriority});", "veryLow|high darkRed|green")]
    [InlineData($"c.Add({ForPriority}); c.Add({General});", "very_low|high darkRed|green")]
    // Insert puts the converter where it says: at the front it is asked first.
    [InlineData($"c.Add({General}); c.Insert(0, {ForPriority});", "very_low|high darkRed|green")]
    [InlineData($"c.Add({ForPriority}); c.Insert(0, {General});", "veryLow|high darkRed|green")]
    [InlineData($"c.Add({General}); c.Insert(1, {ForPriority});", "veryLow|high darkRed|green")]
    [InlineData($"c.Insert(0, {ForPriority});", "very_low|high numbers")]
    [InlineData($"c.Insert(0, {General});", "veryLow|high darkRed|green")]
    // Of two converters for every enum the first decides, as of two for one enum.
    [InlineData($"c.Add({General}); c.Add(new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower));", "veryLow|high darkRed|green")]
    [InlineData($"c.Add(new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower)); c.Add({General});", "very_low|high dark_red|green")]
    [InlineData($"c.Add({General}); c.Insert(0, new JsonStringEnumConverter());", "VeryLow|High DarkRed|Green")]
    public void The_Converters_Are_Asked_In_The_Order_Of_The_List(string statements, string wire)
    {
        var result = Options(statements);

        Assert.Equal(wire, Wire(result));
        Assert.Empty(Codes(result));
    }

    [Theory]
    // A helper is called where its call stands.
    [InlineData($"Json.General(o.JsonSerializerOptions); c.Add({ForPriority});", "veryLow|high darkRed|green")]
    [InlineData($"c.Add({ForPriority}); Json.General(o.JsonSerializerOptions);", "very_low|high darkRed|green")]
    public void A_Helpers_Converters_Stand_Where_The_Helper_Is_Called(string statements, string wire)
    {
        Assert.Equal(wire, Wire(Options(statements)));
    }

    [Fact]
    public void An_Insert_Whose_Position_Cannot_Be_Read_Is_Reported_And_Taken_As_The_Front()
    {
        var result = Options($"c.Add({General}); c.Insert(position, {ForPriority});");

        Assert.Equal("very_low|high darkRed|green", Wire(result));
        var warning = Assert.Single(result.Diagnostics, d => d.Code == "SW1004");
        Assert.Equal("serialization.rest", warning.Subject);
        Assert.Contains("Insert(position,", warning.Message);
    }

    [Theory]
    [InlineData("services.Configure<Microsoft.AspNetCore.Mvc.JsonOptions>")]
    [InlineData("services.PostConfigure<Microsoft.AspNetCore.Mvc.JsonOptions>")]
    public void The_Mvc_Json_Options_Configured_As_Options_Are_Read_Like_AddJsonOptions(string configure)
    {
        var result = Extract($$"""
            services.AddControllers();
            {{configure}}(o =>
            {
                o.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower;
                o.JsonSerializerOptions.Converters.Add({{ForPriority}});
            });
            """);

        Assert.Equal("very_low|high numbers", Wire(result));
        Assert.Equal(NamingConvention.SnakeCase, result.Model.Serialization.Rest.PropertyNaming);
        Assert.Empty(Codes(result));
    }

    [Fact]
    public void The_Mvc_Json_Options_Alone_Are_A_Registration()
    {
        // No AddControllers in this project: the options say that there is JSON for REST.
        var result = Extract($"services.Configure<Microsoft.AspNetCore.Mvc.JsonOptions>(o => o.JsonSerializerOptions.Converters.Add({General}));");

        Assert.Equal("veryLow|high darkRed|green", Wire(result));
        Assert.DoesNotContain("SW1001", Codes(result));
    }

    [Theory]
    [InlineData("Json.AddEnum<Priority>(o.JsonSerializerOptions);", "very_low|high numbers")]
    [InlineData("Json.AddEnum<Priority>(o.JsonSerializerOptions); Json.AddEnum<Colour>(o.JsonSerializerOptions);", "very_low|high dark_red|green")]
    [InlineData("o.JsonSerializerOptions.WithEnum<Colour>();", "numbers dark_red|green")]
    [InlineData("o.JsonSerializerOptions.WithEnum<Colour>().WithEnum<Priority>();", "very_low|high dark_red|green")]
    public void A_Generic_Helper_Converts_The_Enum_It_Is_Called_For(string statements, string wire)
    {
        var result = Options(statements);

        Assert.Equal(wire, Wire(result));
        Assert.Empty(Codes(result));
    }

    [Fact]
    public void A_Type_Parameter_That_Is_Not_The_Helpers_Own_Is_Reported_And_Never_Taken_For_An_Enum()
    {
        var result = Options("Registry<Priority>.Add(o.JsonSerializerOptions);");

        Assert.Equal("numbers numbers", Wire(result));
        var warning = Assert.Single(result.Diagnostics, d => d.Code == "SW1004");
        Assert.Equal("Test.Registry<T>.Add", warning.Subject);
        Assert.Contains("JsonStringEnumConverter<T>", warning.Message);
        Assert.Contains("[JsonConverter(typeof(JsonStringEnumConverter<", warning.Message);
    }

    [Fact]
    public void A_Converter_For_One_Enum_That_Is_Not_Created_In_The_Call_Is_Read_By_Its_Type_And_Its_Policy_Reported()
    {
        var result = Options($"var mine = {ForPriority}; c.Add(mine);");

        // The enum is the variable's type argument; what the policy is, the call does not show.
        Assert.Equal("VeryLow|High numbers", Wire(result));
        var warning = Assert.Single(result.Diagnostics, d => d.Code == "SW1003");
        Assert.Equal("Test.Priority", warning.Subject);
        Assert.Contains("'mine'", warning.Message);
    }

    [Fact]
    public void A_Converter_For_Every_Enum_That_Is_Not_Created_In_The_Call_Is_Read_By_Its_Type_And_Its_Policy_Reported()
    {
        var result = Options("c.Add(Json.Shared);");

        Assert.Equal("VeryLow|High DarkRed|Green", Wire(result));
        var warning = Assert.Single(result.Diagnostics, d => d.Code == "SW1003");
        Assert.Equal("serialization.rest.enumNaming", warning.Subject);
        Assert.Contains("'Json.Shared'", warning.Message);
    }

    [Fact]
    public void A_Class_Derived_From_The_Converter_Is_One_And_Its_Policy_Reported()
    {
        var result = Options("c.Add(new CamelConverter());");

        Assert.Equal("VeryLow|High DarkRed|Green", Wire(result));
        var warning = Assert.Single(result.Diagnostics, d => d.Code == "SW1003");
        Assert.Equal("serialization.rest.enumNaming", warning.Subject);
        Assert.Contains("'new CamelConverter()'", warning.Message);
    }

    [Fact]
    public void A_Converter_That_Is_None_For_Enums_Says_Nothing()
    {
        var result = Options("foreach (var converter in new JsonSerializerOptions().Converters) c.Add(converter);");

        Assert.Equal("numbers numbers", Wire(result));
        Assert.Empty(Codes(result));
    }

    [Theory]
    [InlineData("o.JsonSerializerOptions.TypeInfoResolverChain.Insert(0, StringEnumsContext.Default);")]
    [InlineData("o.JsonSerializerOptions.TypeInfoResolverChain.Add(StringEnumsContext.Default);")]
    [InlineData("o.JsonSerializerOptions.TypeInfoResolver = StringEnumsContext.Default;")]
    [InlineData("o.JsonSerializerOptions.TypeInfoResolver = JsonTypeInfoResolver.Combine(StringsContext.Default, StringEnumsContext.Default);")]
    public void A_Source_Generation_Context_That_Writes_Enums_As_Strings_Is_Reported(string statement)
    {
        var result = Options(statement);

        // Which enums the context serves is not read: they stay numbers, and the warning says so.
        Assert.Equal("numbers numbers", Wire(result));
        var warning = Assert.Single(result.Diagnostics, d => d.Code == "SW1004");
        Assert.Equal("serialization.rest", warning.Subject);
        Assert.Contains("StringEnumsContext", warning.Message);
        Assert.Contains("UseStringEnumConverter", warning.Message);
    }

    [Theory]
    [InlineData("o.JsonSerializerOptions.TypeInfoResolverChain.Insert(0, StringsContext.Default);")]
    [InlineData("o.JsonSerializerOptions.TypeInfoResolver = new DefaultJsonTypeInfoResolver();")]
    public void A_Resolver_That_Says_Nothing_About_Enums_Is_Not_Reported(string statement)
    {
        Assert.Empty(Codes(Options(statement)));
    }
}
