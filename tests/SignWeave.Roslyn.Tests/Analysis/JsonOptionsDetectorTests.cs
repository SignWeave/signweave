using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using SignWeave.Core.IR;
using SignWeave.Roslyn.Analysis;
using SignWeave.Roslyn.Tests.Fixtures;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SignWeave.Roslyn.Tests.Analysis;

public sealed class JsonOptionsDetectorTests
{
    [Fact]
    public void Detects_CamelCase_Property_Naming_For_Rest_From_Standard_AddJsonOptions_Pattern()
    {
        var compilation = CompilationFixture.Build("""
            using Microsoft.AspNetCore.Builder;
            using Microsoft.Extensions.DependencyInjection;
            using System.Text.Json;

            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddControllers().AddJsonOptions(o =>
                o.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase);
            """);

        var (context, _) = JsonOptionsDetector.Detect(compilation);

        Assert.Equal(NamingConvention.CamelCase, context.Rest.PropertyNaming);
    }

    [Fact]
    public void Detects_StringEnumConverter_Naming_For_Rest()
    {
        var compilation = CompilationFixture.Build("""
            using Microsoft.AspNetCore.Builder;
            using Microsoft.Extensions.DependencyInjection;
            using System.Text.Json;
            using System.Text.Json.Serialization;

            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddControllers().AddJsonOptions(o =>
                o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase)));
            """);

        var (context, _) = JsonOptionsDetector.Detect(compilation);

        Assert.Equal(NamingConvention.CamelCase, context.Rest.DefaultEnumNaming);
    }

    [Fact]
    public void Detects_Both_Naming_And_Enum_Converter_For_Rest_From_Multiline_Lambda()
    {
        var compilation = CompilationFixture.Build("""
            using Microsoft.AspNetCore.Builder;
            using Microsoft.Extensions.DependencyInjection;
            using System.Text.Json;
            using System.Text.Json.Serialization;

            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddControllers().AddJsonOptions(o =>
            {
                o.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
                o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
            });
            """);

        var (context, _) = JsonOptionsDetector.Detect(compilation);

        Assert.Equal(NamingConvention.CamelCase, context.Rest.PropertyNaming);
        Assert.Equal(NamingConvention.CamelCase, context.Rest.DefaultEnumNaming);
    }

    [Fact]
    public void Detects_SignalR_Configuration_Independently_Of_Rest()
    {
        var compilation = CompilationFixture.Build("""
            using Microsoft.AspNetCore.Builder;
            using Microsoft.Extensions.DependencyInjection;
            using System.Text.Json;
            using System.Text.Json.Serialization;

            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddSignalR().AddJsonProtocol(o =>
            {
                o.PayloadSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
                o.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
            });
            """);

        var (context, _) = JsonOptionsDetector.Detect(compilation);

        Assert.Equal(NamingConvention.CamelCase, context.SignalR.PropertyNaming);
        Assert.Equal(NamingConvention.CamelCase, context.SignalR.DefaultEnumNaming);
        Assert.Equal(NamingConvention.AsWritten, context.Rest.PropertyNaming);
    }

    [Fact]
    public void Detects_Both_Surfaces_When_Configured()
    {
        var compilation = CompilationFixture.Build("""
            using Microsoft.AspNetCore.Builder;
            using Microsoft.Extensions.DependencyInjection;
            using System.Text.Json;
            using System.Text.Json.Serialization;

            var builder = WebApplication.CreateBuilder(args);

            builder.Services.AddControllers().AddJsonOptions(o =>
            {
                o.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
                o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
            });

            builder.Services.AddSignalR().AddJsonProtocol(o =>
            {
                o.PayloadSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower;
                o.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.KebabCaseLower));
            });
            """);

        var (context, warnings) = JsonOptionsDetector.Detect(compilation);

        Assert.Equal(NamingConvention.CamelCase, context.Rest.PropertyNaming);
        Assert.Equal(NamingConvention.CamelCase, context.Rest.DefaultEnumNaming);
        Assert.Equal(NamingConvention.SnakeCase, context.SignalR.PropertyNaming);
        Assert.Equal(NamingConvention.KebabCase, context.SignalR.DefaultEnumNaming);
        Assert.Empty(warnings);
    }

    [Fact]
    public void Falls_Back_To_AsWritten_With_Warning_When_No_Configuration_Detected()
    {
        var compilation = CompilationFixture.Build("""
            using Microsoft.AspNetCore.Builder;

            var builder = WebApplication.CreateBuilder(args);
            // Note: no AddControllers() / AddSignalR() / AddJsonOptions() / AddJsonProtocol() at all.
            """);

        var (context, warnings) = JsonOptionsDetector.Detect(compilation);

        Assert.Equal(NamingConvention.AsWritten, context.Rest.PropertyNaming);
        Assert.Equal(NamingConvention.AsWritten, context.Rest.DefaultEnumNaming);
        Assert.Equal(NamingConvention.AsWritten, context.SignalR.PropertyNaming);
        Assert.Equal(NamingConvention.AsWritten, context.SignalR.DefaultEnumNaming);
        Assert.Equal(2, warnings.Count);   // One per surface.
    }

    [Fact]
    public void Falls_Back_To_Syntactic_Name_Search_When_SemanticModel_Cannot_Resolve_Helper()
    {
        // Simulate the isolated-build scenario: build a Compilation that has the lambda
        // calling ConfigureJson by name, but lacks the references needed for the
        // SemanticModel to resolve the helper method's symbol/syntax.
        var programTree = CSharpSyntaxTree.ParseText("""
            class Startup
            {
                public static void Configure()
                {
                    Services.AddControllers().AddJsonOptions(o => ConfigureJson(o.JsonSerializerOptions));
                    Services.AddSignalR().AddJsonProtocol(o => ConfigureJson(o.PayloadSerializerOptions));
                }
                static object Services => null!;
            }
            """);

        var helperTree = CSharpSyntaxTree.ParseText("""
            using System.Text.Json;
            using System.Text.Json.Serialization;

            static class Helpers
            {
                public static void ConfigureJson(JsonSerializerOptions o)
                {
                    o.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
                    o.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
                }
            }
            """);

        // Minimal references — only mscorlib / System.Text.Json. NOT the AspNetCore extensions
        // that define AddJsonOptions, so the SemanticModel cannot fully bind the lambda's
        // outer call site. This forces pass-2's SemanticModel.GetSymbolInfo to return null
        // for the inner ConfigureJson invocation in many environments.
        var compilation = CSharpCompilation.Create(
            "RepoIsolated",
            new[] { programTree, helperTree },
            new[]
            {
                MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
                MetadataReference.CreateFromFile(typeof(JsonSerializerOptions).Assembly.Location),
                MetadataReference.CreateFromFile(typeof(JsonStringEnumConverter).Assembly.Location),
            });

        var (context, warnings) = JsonOptionsDetector.Detect(compilation);

        Assert.Equal(NamingConvention.CamelCase, context.Rest.PropertyNaming);
        Assert.Equal(NamingConvention.CamelCase, context.Rest.DefaultEnumNaming);
        Assert.Equal(NamingConvention.CamelCase, context.SignalR.PropertyNaming);
        Assert.Equal(NamingConvention.CamelCase, context.SignalR.DefaultEnumNaming);
        Assert.Empty(warnings);
    }
}
