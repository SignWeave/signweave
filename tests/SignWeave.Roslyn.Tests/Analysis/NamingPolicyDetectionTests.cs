using SignWeave.Config;
using SignWeave.Core.Diagnostics;
using SignWeave.Core.IR;
using SignWeave.Roslyn.Analysis;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Analysis;

/// <summary>
/// #164: every built-in <c>JsonNamingPolicy</c> and <c>null</c> are read as what they do, for
/// properties and for the enum converter; a policy that cannot be evaluated from the source is
/// reported with <c>SW1003</c>, which names the config key that says what it does.
/// </summary>
public sealed class NamingPolicyDetectionTests
{
    private static string Program(string options, string more = "") => $$"""
        using System.Text.Json;
        using System.Text.Json.Serialization;
        using Microsoft.AspNetCore.Builder;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.Extensions.DependencyInjection;

        var builder = WebApplication.CreateBuilder(args);
        builder.Services.AddControllers().AddJsonOptions(o =>
        {
            {{options}}
        });

        {{more}}

        public sealed class ShoutingPolicy : JsonNamingPolicy
        {
            public override string ConvertName(string name) => name.ToUpperInvariant();
        }

        public static class Policies
        {
            public static readonly JsonNamingPolicy Shared = JsonNamingPolicy.SnakeCaseLower;
            public static JsonNamingPolicy Pick() => JsonNamingPolicy.SnakeCaseLower;
        }

        public enum Kind { NextDay }
        public sealed record Item(string OrderId, Kind Kind);

        [ApiController, Route("items")]
        public sealed class ItemsController : ControllerBase
        {
            [HttpGet] public ActionResult<Item> Get() => default!;
        }
        """;

    private static JsonOptionsDetector.JsonDetection Detect(string options, SerializationOverride? overrides = null)
        => JsonOptionsDetector.DetectAll(CompilationFixture.Build(Program(options)), overrides);

    [Theory]
    [InlineData("JsonNamingPolicy.CamelCase", NamingConvention.CamelCase)]
    [InlineData("JsonNamingPolicy.SnakeCaseLower", NamingConvention.SnakeCase)]
    [InlineData("JsonNamingPolicy.SnakeCaseUpper", NamingConvention.ScreamingSnakeCase)]
    [InlineData("JsonNamingPolicy.KebabCaseLower", NamingConvention.KebabCase)]
    [InlineData("JsonNamingPolicy.KebabCaseUpper", NamingConvention.ScreamingKebabCase)]
    [InlineData("System.Text.Json.JsonNamingPolicy.KebabCaseUpper", NamingConvention.ScreamingKebabCase)]
    // No policy: the names as written, which is how a backend keeps PascalCase JSON.
    [InlineData("null", NamingConvention.AsWritten)]
    [InlineData("null!", NamingConvention.AsWritten)]
    [InlineData("(null)", NamingConvention.AsWritten)]
    [InlineData("default", NamingConvention.AsWritten)]
    [InlineData("default(JsonNamingPolicy)", NamingConvention.AsWritten)]
    [InlineData("(JsonNamingPolicy?)null", NamingConvention.AsWritten)]
    public void A_Built_In_Property_Naming_Policy_And_Null_Are_Read(string policy, NamingConvention expected)
    {
        var detection = Detect($"o.JsonSerializerOptions.PropertyNamingPolicy = {policy};");

        Assert.Equal(expected, detection.Context.Rest.PropertyNaming);
        Assert.DoesNotContain(detection.Warnings, w => w.Descriptor == DiagnosticCatalog.NamingPolicyUnreadable);
    }

    [Theory]
    [InlineData("new JsonStringEnumConverter()", NamingConvention.AsWritten)]
    [InlineData("new JsonStringEnumConverter(null)", NamingConvention.AsWritten)]
    [InlineData("new JsonStringEnumConverter(namingPolicy: null, allowIntegerValues: false)", NamingConvention.AsWritten)]
    [InlineData("new JsonStringEnumConverter(JsonNamingPolicy.CamelCase)", NamingConvention.CamelCase)]
    [InlineData("new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower)", NamingConvention.SnakeCase)]
    [InlineData("new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseUpper)", NamingConvention.ScreamingSnakeCase)]
    [InlineData("new JsonStringEnumConverter(JsonNamingPolicy.KebabCaseLower)", NamingConvention.KebabCase)]
    [InlineData("new JsonStringEnumConverter(JsonNamingPolicy.KebabCaseUpper)", NamingConvention.ScreamingKebabCase)]
    [InlineData("new JsonStringEnumConverter(JsonNamingPolicy.KebabCaseUpper, false)", NamingConvention.ScreamingKebabCase)]
    [InlineData("new JsonStringEnumConverter(allowIntegerValues: false, namingPolicy: JsonNamingPolicy.KebabCaseUpper)", NamingConvention.ScreamingKebabCase)]
    [InlineData("new JsonStringEnumConverter(allowIntegerValues: false)", NamingConvention.AsWritten)]
    public void A_Built_In_Enum_Naming_Policy_And_None_Are_Read(string converter, NamingConvention expected)
    {
        var detection = Detect($"o.JsonSerializerOptions.Converters.Add({converter});");

        Assert.True(detection.Context.Rest.StringEnumsEnabled);
        Assert.Equal(expected, detection.Context.Rest.DefaultEnumNaming);
        Assert.DoesNotContain(detection.Warnings, w => w.Descriptor == DiagnosticCatalog.NamingPolicyUnreadable);
    }

    [Theory]
    [InlineData("new ShoutingPolicy()")]
    [InlineData("Policies.Shared")]
    [InlineData("Policies.Pick()")]
    [InlineData("args.Length > 0 ? JsonNamingPolicy.CamelCase : null")]
    public void A_Property_Naming_Policy_That_Cannot_Be_Evaluated_Is_Reported_And_Taken_As_Written(string policy)
    {
        var detection = Detect($"o.JsonSerializerOptions.PropertyNamingPolicy = {policy};");

        var warning = Assert.Single(detection.Warnings, w => w.Descriptor == DiagnosticCatalog.NamingPolicyUnreadable);
        Assert.Equal("SW1003", warning.Descriptor.Code);
        Assert.Equal("serialization.rest.propertyNaming", warning.Subject);
        Assert.Contains(policy, warning.Message);
        Assert.Contains("serialization.rest.propertyNaming", warning.Message);
        Assert.Equal(NamingConvention.AsWritten, detection.Context.Rest.PropertyNaming);
    }

    [Theory]
    [InlineData("new JsonStringEnumConverter(new ShoutingPolicy())", "new ShoutingPolicy()")]
    [InlineData("new JsonStringEnumConverter(Policies.Shared)", "Policies.Shared")]
    [InlineData("new JsonStringEnumConverter(allowIntegerValues: true, namingPolicy: Policies.Pick())", "Policies.Pick()")]
    public void An_Enum_Naming_Policy_That_Cannot_Be_Evaluated_Is_Reported_And_Taken_As_Written(string converter, string policy)
    {
        var detection = Detect($"o.JsonSerializerOptions.Converters.Add({converter});");

        var warning = Assert.Single(detection.Warnings, w => w.Descriptor == DiagnosticCatalog.NamingPolicyUnreadable);
        Assert.Equal("serialization.rest.enumNaming", warning.Subject);
        Assert.Contains(policy, warning.Message);
        Assert.True(detection.Context.Rest.StringEnumsEnabled);
        Assert.Equal(NamingConvention.AsWritten, detection.Context.Rest.DefaultEnumNaming);
    }

    [Fact]
    public void The_Config_Override_Says_What_The_Policy_Does_And_Ends_The_Warning()
    {
        var overrides = new SerializationOverride { Rest = new SurfaceOverride { PropertyNaming = "SCREAMING-KEBAB-CASE", EnumNaming = "kebab-case-upper" } };
        var detection = Detect(
            "o.JsonSerializerOptions.PropertyNamingPolicy = new ShoutingPolicy(); o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter(new ShoutingPolicy()));",
            overrides);

        Assert.DoesNotContain(detection.Warnings, w => w.Descriptor == DiagnosticCatalog.NamingPolicyUnreadable);
        Assert.Equal(NamingConvention.ScreamingKebabCase, detection.Context.Rest.PropertyNaming);
        Assert.Equal(NamingConvention.ScreamingKebabCase, detection.Context.Rest.DefaultEnumNaming);
    }

    [Fact]
    public void A_Later_Assignment_That_Can_Be_Read_Replaces_One_That_Cannot()
    {
        var detection = Detect(
            "o.JsonSerializerOptions.PropertyNamingPolicy = new ShoutingPolicy(); o.JsonSerializerOptions.PropertyNamingPolicy = null;");

        Assert.Equal(NamingConvention.AsWritten, detection.Context.Rest.PropertyNaming);
        Assert.DoesNotContain(detection.Warnings, w => w.Descriptor == DiagnosticCatalog.NamingPolicyUnreadable);
    }

    [Theory]
    // Another options object that is set up inside the lambda is not the one being configured.
    [InlineData("var other = new JsonSerializerOptions(); other.PropertyNamingPolicy = Policies.Pick(); other.Converters.Add(new JsonStringEnumConverter(Policies.Pick())); other.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;")]
    [InlineData("var other = new JsonSerializerOptions(); other.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower; other.Converters.Add(new JsonStringEnumConverter());")]
    [InlineData("Holder.Shared.PropertyNamingPolicy = null; Holder.Shared.Converters.Add(new JsonStringEnumConverter());")]
    public void Settings_Of_Another_Options_Object_Inside_The_Lambda_Do_Not_Count(string statements)
    {
        var detection = JsonOptionsDetector.DetectAll(CompilationFixture.Build(
            Program(statements) + "\npublic static class Holder { public static readonly JsonSerializerOptions Shared = new(); }"));

        // What the server does: the framework default, since nothing is set on its options.
        Assert.Equal(NamingConvention.CamelCase, detection.Context.Rest.PropertyNaming);
        Assert.False(detection.Context.Rest.StringEnumsEnabled);
        Assert.Equal(IgnoreCondition.Never, detection.Context.Rest.DefaultIgnoreCondition);
        Assert.DoesNotContain(detection.Warnings, w => w.Descriptor == DiagnosticCatalog.NamingPolicyUnreadable);
    }

    [Theory]
    [InlineData("var json = o.JsonSerializerOptions; json.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower; json.Converters.Add(new JsonStringEnumConverter());")]
    [InlineData("var json = o.JsonSerializerOptions; var same = json; same.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower; same.Converters.Add(new JsonStringEnumConverter());")]
    [InlineData("JsonSerializerOptions json = o.JsonSerializerOptions!; (json).PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower; json.Converters.Add(new JsonStringEnumConverter());")]
    [InlineData("Apply(o.JsonSerializerOptions); static void Apply(JsonSerializerOptions target) { var other = new JsonSerializerOptions(); other.PropertyNamingPolicy = null; target.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower; target.Converters.Add(new JsonStringEnumConverter()); }")]
    public void Settings_Through_A_Local_Alias_Or_A_Helpers_Parameter_Count(string statements)
    {
        var detection = Detect(statements);

        Assert.Equal(NamingConvention.SnakeCase, detection.Context.Rest.PropertyNaming);
        Assert.True(detection.Context.Rest.StringEnumsEnabled);
    }

    [Fact]
    public void The_Warning_Is_Reported_Only_For_A_Surface_The_Project_Has()
    {
        // No controller: no REST payload exists whose names could be wrong.
        var compilation = CompilationFixture.Build("""
            using System.Text.Json;
            using Microsoft.AspNetCore.Builder;
            using Microsoft.Extensions.DependencyInjection;

            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddControllers().AddJsonOptions(o => o.JsonSerializerOptions.PropertyNamingPolicy = Make());

            static JsonNamingPolicy Make() => JsonNamingPolicy.CamelCase;
            """);

        var result = SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Test",
            Target = "typescript",
        });

        Assert.DoesNotContain(result.Diagnostics, d => d.Descriptor == DiagnosticCatalog.NamingPolicyUnreadable);
    }

    [Fact]
    public void The_Wire_Names_Of_The_Model_Follow_The_Policies()
    {
        var result = SymbolExtractor.ExtractFromCompilation(
            CompilationFixture.Build(Program(
                "o.JsonSerializerOptions.PropertyNamingPolicy = null; o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.KebabCaseUpper));")),
            new ExtractionOptions { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", SourceProjectName = "Test", Target = "typescript" });

        Assert.Equal(NamingConvention.AsWritten, result.Model.Serialization.Rest.PropertyNaming);
        var kind = Assert.IsType<EnumType>(result.Model.Types.Single(t => t.Name == "Kind"));
        Assert.Equal("NEXT-DAY", Assert.Single(kind.Members).WireName);
    }

    [Fact]
    public void An_Unreadable_Policy_In_The_Http_Json_Options_Is_Reported_Instead_Of_Compared()
    {
        // AddJsonOptions is read; the HTTP JSON options, which write IResult responses, are not.
        var compilation = CompilationFixture.Build(Program(
            "o.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;",
            "builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.PropertyNamingPolicy = new ShoutingPolicy());"));

        var detection = JsonOptionsDetector.DetectAll(compilation);

        var warning = Assert.Single(detection.Warnings, w => w.Descriptor == DiagnosticCatalog.NamingPolicyUnreadable);
        Assert.Equal("serialization.rest", warning.Subject);
        Assert.Contains("ConfigureHttpJsonOptions", warning.Message);
        // Nothing is known about it, so nothing is claimed to differ (SW1002).
        Assert.Equal(detection.Context.Rest.PropertyNaming, detection.HttpResults!.PropertyNaming);
    }
}
