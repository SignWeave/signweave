using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using SignWeave.Config;
using SignWeave.Core.IR;
using SignWeave.Roslyn.Analysis;
using SignWeave.Roslyn.Tests.Fixtures;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SignWeave.Roslyn.Tests.Analysis;

public sealed class JsonOptionsDetectorTests
{
    [Fact]
    public void Rest_PropertyNaming_Override_Wins_And_Suppresses_No_Registration_Warning()
    {
        // No REST JSON registration at all: the detector would otherwise fall back to
        // AsWritten and emit a warning for the REST surface.
        var compilation = CompilationFixture.Build("""
            using Microsoft.AspNetCore.Builder;

            var builder = WebApplication.CreateBuilder(args);
            // No AddControllers() / AddJsonOptions() at all.
            """);

        var overrides = new SerializationOverride
        {
            Rest = new SurfaceOverride { PropertyNaming = "camelCase" },
        };

        var (context, warnings) = JsonOptionsDetector.Detect(compilation, overrides);

        // Override wins over the AsWritten fallback...
        Assert.Equal(NamingConvention.CamelCase, context.Rest.PropertyNaming);
        // ...and suppresses the REST warning, while SignalR (no override) still warns.
        Assert.DoesNotContain(warnings, w => w.Subject == "serialization.rest");
        Assert.Contains(warnings, w => w.Subject == "serialization.signalR");
    }

    [Fact]
    public void Rest_PropertyNaming_Override_Beats_Detected_Policy()
    {
        // Program.cs configures REST as camelCase; the override forces snake_case.
        var compilation = CompilationFixture.Build("""
            using Microsoft.AspNetCore.Builder;
            using Microsoft.Extensions.DependencyInjection;
            using System.Text.Json;

            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddControllers().AddJsonOptions(o =>
                o.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase);
            """);

        var overrides = new SerializationOverride
        {
            Rest = new SurfaceOverride { PropertyNaming = "snake_case" },
        };

        var (context, _) = JsonOptionsDetector.Detect(compilation, overrides);

        Assert.Equal(NamingConvention.SnakeCase, context.Rest.PropertyNaming);
    }

    [Fact]
    public void No_Override_Leaves_Detection_Unchanged()
    {
        var compilation = CompilationFixture.Build("""
            using Microsoft.AspNetCore.Builder;
            using Microsoft.Extensions.DependencyInjection;
            using System.Text.Json;

            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddControllers().AddJsonOptions(o =>
                o.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase);
            """);

        // A serialization block with no propertyNaming set must not change detection.
        var overrides = new SerializationOverride { Rest = new SurfaceOverride() };

        var (context, _) = JsonOptionsDetector.Detect(compilation, overrides);

        Assert.Equal(NamingConvention.CamelCase, context.Rest.PropertyNaming);
    }

    [Fact]
    public void Rest_EnumNaming_Override_Forces_String_Enums_Even_When_No_Converter_Is_Detected()
    {
        // A real consumer's shape: converters are copied from a shared JsonSerializerOptions via a
        // loop, so the detector's literal `new JsonStringEnumConverter(...)` match never fires
        // and HasStringEnumConverter stays false. The override is the escape hatch.
        var compilation = CompilationFixture.Build("""
            using Microsoft.AspNetCore.Builder;
            using Microsoft.Extensions.DependencyInjection;
            using System.Text.Json;
            using System.Text.Json.Serialization;

            var sharedOptions = new JsonSerializerOptions
            {
                Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
            };

            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddControllers().AddJsonOptions(json =>
            {
                foreach (var converter in sharedOptions.Converters)
                    json.JsonSerializerOptions.Converters.Add(converter);
            });
            """);

        var overrides = new SerializationOverride
        {
            Rest = new SurfaceOverride { EnumNaming = "camelCase" },
        };

        var (context, _) = JsonOptionsDetector.Detect(compilation, overrides);

        Assert.True(context.Rest.StringEnumsEnabled);
        Assert.Equal(NamingConvention.CamelCase, context.Rest.DefaultEnumNaming);
    }

    [Fact]
    public void Rest_EnumNaming_Override_Wins_And_Suppresses_No_Registration_Warning()
    {
        var compilation = CompilationFixture.Build("""
            using Microsoft.AspNetCore.Builder;

            var builder = WebApplication.CreateBuilder(args);
            // No AddControllers() / AddJsonOptions() at all.
            """);

        var overrides = new SerializationOverride
        {
            Rest = new SurfaceOverride { EnumNaming = "snake_case" },
        };

        var (context, warnings) = JsonOptionsDetector.Detect(compilation, overrides);

        Assert.True(context.Rest.StringEnumsEnabled);
        Assert.Equal(NamingConvention.SnakeCase, context.Rest.DefaultEnumNaming);
        Assert.DoesNotContain(warnings, w => w.Subject == "serialization.rest");
        Assert.Contains(warnings, w => w.Subject == "serialization.signalR");
    }

    [Fact]
    public void Rest_EnumNaming_Override_Beats_Detected_Converter_Naming()
    {
        // Program.cs registers a string converter with CamelCase; the override forces SnakeCase.
        var compilation = CompilationFixture.Build("""
            using Microsoft.AspNetCore.Builder;
            using Microsoft.Extensions.DependencyInjection;
            using System.Text.Json;
            using System.Text.Json.Serialization;

            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddControllers().AddJsonOptions(o =>
                o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase)));
            """);

        var overrides = new SerializationOverride
        {
            Rest = new SurfaceOverride { EnumNaming = "snake_case" },
        };

        var (context, _) = JsonOptionsDetector.Detect(compilation, overrides);

        Assert.True(context.Rest.StringEnumsEnabled);
        Assert.Equal(NamingConvention.SnakeCase, context.Rest.DefaultEnumNaming);
    }

    [Fact]
    public void No_EnumNaming_Override_Leaves_Numeric_Enum_Detection_Unchanged()
    {
        var compilation = CompilationFixture.Build("""
            using Microsoft.AspNetCore.Builder;
            using Microsoft.Extensions.DependencyInjection;
            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddControllers().AddJsonOptions(o => { });
            """);

        var overrides = new SerializationOverride { Rest = new SurfaceOverride() };

        var (context, _) = JsonOptionsDetector.Detect(compilation, overrides);

        Assert.False(context.Rest.StringEnumsEnabled);
    }

    // ── DefaultIgnoreCondition (#200, ADR 0033) ──

    [Theory]
    [InlineData("o.JsonSerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull", IgnoreCondition.WhenWritingNull)]
    [InlineData("o.JsonSerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault", IgnoreCondition.WhenWritingDefault)]
    [InlineData("o.JsonSerializerOptions.DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull", IgnoreCondition.WhenWritingNull)]
    [InlineData("o.JsonSerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.Never", IgnoreCondition.Never)]
    // Accepted by the serializer and without an effect there (JsonMemberPremiseTests).
    [InlineData("o.JsonSerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWriting", IgnoreCondition.Never)]
    [InlineData("o.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase", IgnoreCondition.Never)]
    public void Detects_The_Default_Ignore_Condition_For_Rest(string assignment, IgnoreCondition expected)
    {
        var compilation = CompilationFixture.Build($$"""
            using Microsoft.AspNetCore.Builder;
            using Microsoft.Extensions.DependencyInjection;
            using System.Text.Json;
            using System.Text.Json.Serialization;

            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddControllers().AddJsonOptions(o => {{assignment}});
            """);

        var (context, _) = JsonOptionsDetector.Detect(compilation);

        Assert.Equal(expected, context.Rest.DefaultIgnoreCondition);
        Assert.Equal(IgnoreCondition.Never, context.SignalR.DefaultIgnoreCondition);
    }

    [Fact]
    public void Detects_The_Default_Ignore_Condition_Per_Surface_And_In_A_Helper()
    {
        var compilation = CompilationFixture.Build("""
            using Microsoft.AspNetCore.Builder;
            using Microsoft.Extensions.DependencyInjection;
            using System.Text.Json;
            using System.Text.Json.Serialization;

            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddControllers().AddJsonOptions(o => Configure(o.JsonSerializerOptions));
            builder.Services.AddSignalR().AddJsonProtocol(o =>
                o.PayloadSerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault);
            builder.Services.ConfigureHttpJsonOptions(o =>
                o.SerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull);

            static void Configure(JsonSerializerOptions options)
            {
                options.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
            }
            """);

        var detection = JsonOptionsDetector.DetectAll(compilation);

        Assert.Equal(IgnoreCondition.WhenWritingNull, detection.Context.Rest.DefaultIgnoreCondition);
        Assert.Equal(IgnoreCondition.WhenWritingDefault, detection.Context.SignalR.DefaultIgnoreCondition);
        Assert.Equal(IgnoreCondition.WhenWritingNull, detection.HttpResults!.DefaultIgnoreCondition);
    }

    [Fact]
    public void Rest_DefaultIgnoreCondition_Override_Beats_Detection_And_Leaves_The_Naming_Warning_Alone()
    {
        var configured = CompilationFixture.Build("""
            using Microsoft.AspNetCore.Builder;
            using Microsoft.Extensions.DependencyInjection;
            using System.Text.Json.Serialization;

            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddControllers().AddJsonOptions(o =>
                o.JsonSerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull);
            """);
        var never = new SerializationOverride { Rest = new SurfaceOverride { DefaultIgnoreCondition = "never" } };

        Assert.Equal(IgnoreCondition.Never, JsonOptionsDetector.Detect(configured, never).Context.Rest.DefaultIgnoreCondition);

        // Pinning the ignore condition says nothing about names: without a registration SW1001 stays.
        var unconfigured = CompilationFixture.Build("var x = 1;");
        var whenNull = new SerializationOverride { Rest = new SurfaceOverride { DefaultIgnoreCondition = "whenWritingNull" } };
        var (context, warnings) = JsonOptionsDetector.Detect(unconfigured, whenNull);

        Assert.Equal(IgnoreCondition.WhenWritingNull, context.Rest.DefaultIgnoreCondition);
        Assert.Contains(warnings, w => w.Subject == "serialization.rest");
    }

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
    public void Falls_Back_To_CamelCase_When_Registration_Present_But_No_Explicit_PropertyNamingPolicy()
    {
        var compilation = CompilationFixture.Build("""
            using Microsoft.AspNetCore.Builder;
            using Microsoft.Extensions.DependencyInjection;
            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddControllers().AddJsonOptions(o => { /* no explicit PropertyNamingPolicy */ });
            """);

        var (context, warnings) = JsonOptionsDetector.Detect(compilation);

        Assert.Equal(NamingConvention.CamelCase, context.Rest.PropertyNaming);
        // A hub only runs with AddSignalR: without the call, its defaults are assumed (#62).
        Assert.Equal(NamingConvention.CamelCase, context.SignalR.PropertyNaming);
        Assert.Single(warnings); // only SignalR surface warns (no SignalR registration present)
    }

    [Fact]
    public void Falls_Back_To_AsWritten_With_Warning_When_No_Registration_Detected()
    {
        var compilation = CompilationFixture.Build("""
            using Microsoft.AspNetCore.Builder;

            var builder = WebApplication.CreateBuilder(args);
            // Note: no AddControllers() / AddSignalR() / AddJsonOptions() / AddJsonProtocol() at all.
            """);

        var (context, warnings) = JsonOptionsDetector.Detect(compilation);

        Assert.Equal(NamingConvention.AsWritten, context.Rest.PropertyNaming);
        Assert.Equal(NamingConvention.AsWritten, context.Rest.DefaultEnumNaming);
        Assert.Equal(NamingConvention.CamelCase, context.SignalR.PropertyNaming);
        Assert.Equal(NamingConvention.AsWritten, context.SignalR.DefaultEnumNaming);
        Assert.Equal(2, warnings.Count);   // One per surface.
        Assert.All(warnings, w => Assert.Equal("SW1001", w.Code));
    }

    [Fact]
    public void Falls_Back_To_CamelCase_For_SignalR_When_AddSignalR_Present_Without_Explicit_Policy()
    {
        var compilation = CompilationFixture.Build("""
            using Microsoft.AspNetCore.Builder;
            using Microsoft.Extensions.DependencyInjection;
            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddSignalR().AddJsonProtocol(o => { });
            """);

        var (context, warnings) = JsonOptionsDetector.Detect(compilation);

        Assert.Equal(NamingConvention.CamelCase, context.SignalR.PropertyNaming);
        Assert.Equal(NamingConvention.AsWritten, context.Rest.PropertyNaming); // no REST registration
        Assert.Single(warnings); // only REST surface warns
    }

    [Fact]
    public void Detector_Sets_StringEnumsEnabled_True_When_JsonStringEnumConverter_Registered()
    {
        var compilation = CompilationFixture.Build("""
            using Microsoft.AspNetCore.Builder;
            using Microsoft.Extensions.DependencyInjection;
            using System.Text.Json.Serialization;
            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddControllers().AddJsonOptions(o =>
                o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
            """);
        var (context, _) = JsonOptionsDetector.Detect(compilation);
        Assert.True(context.Rest.StringEnumsEnabled);
    }

    [Fact]
    public void Detector_Sets_StringEnumsEnabled_False_When_No_Converter()
    {
        var compilation = CompilationFixture.Build("""
            using Microsoft.AspNetCore.Builder;
            using Microsoft.Extensions.DependencyInjection;
            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddControllers().AddJsonOptions(o => { });
            """);
        var (context, _) = JsonOptionsDetector.Detect(compilation);
        Assert.False(context.Rest.StringEnumsEnabled);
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

    /// <summary>
    /// Builds an isolated-build compilation: the sources are present but the ASP.NET Core
    /// extension references that define AddJsonOptions/AddJsonProtocol are absent, so the
    /// SemanticModel cannot fully bind the outer call site (the state a consumer csproj build
    /// hits outside the SignWeave repo).
    /// </summary>
    private static Compilation IsolatedBuild(params string[] sources)
    {
        var trees = sources.Select(s => CSharpSyntaxTree.ParseText(s)).ToArray();
        return CSharpCompilation.Create(
            "RepoIsolated",
            trees,
            new[]
            {
                MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
                MetadataReference.CreateFromFile(typeof(JsonSerializerOptions).Assembly.Location),
                MetadataReference.CreateFromFile(typeof(JsonStringEnumConverter).Assembly.Location),
            });
    }

    // The following two tests deliberately use SnakeCaseLower (not camelCase): when detection
    // fails, BuildJsonContext falls back to camelCase because a registration is present
    // (ADR-0015), which would mask a mis-detection. Asserting SnakeCase — and the enum-converter
    // signals, which have no such fallback — proves the helper body was actually traced.

    [Fact]
    public void Traces_ExpressionBodied_LocalFunction_Helper_In_Isolated_Build()
    {
        // "local functions" arm of #4: an expression-bodied local function helper reached from
        // the AddJsonOptions/AddJsonProtocol lambda. Pre-fix this mis-detected as camelCase
        // because the walk gated on a non-null block Body and skipped the `=> ...` expression body.
        var compilation = IsolatedBuild("""
            using System.Text.Json;
            using System.Text.Json.Serialization;
            class Startup
            {
                public static void Configure()
                {
                    Services.AddControllers().AddJsonOptions(o => ConfigureRest(o.JsonSerializerOptions));
                    Services.AddSignalR().AddJsonProtocol(o => ConfigureHub(o.PayloadSerializerOptions));

                    static void ConfigureRest(JsonSerializerOptions o) => o.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower;
                    static void ConfigureHub(JsonSerializerOptions o) => o.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower;
                }
                static dynamic Services => null!;
            }
            """);

        var (context, warnings) = JsonOptionsDetector.Detect(compilation);

        Assert.Equal(NamingConvention.SnakeCase, context.Rest.PropertyNaming);
        Assert.Equal(NamingConvention.SnakeCase, context.SignalR.PropertyNaming);
        Assert.Empty(warnings);
    }

    [Fact]
    public void Traces_LambdaValued_Helper_Variable_In_Isolated_Build()
    {
        // "lambdas" arm of #4: the helper is a lambda assigned to a local, invoked from the
        // AddJsonOptions lambda. The invocation binds to a delegate (no source declaration), so
        // neither the method nor local-function search found it; pre-fix mis-detected as camelCase.
        var compilation = IsolatedBuild("""
            using System;
            using System.Text.Json;
            using System.Text.Json.Serialization;
            class Startup
            {
                public static void Configure()
                {
                    Action<JsonSerializerOptions> configureJson = o =>
                    {
                        o.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower;
                        o.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower));
                    };
                    Services.AddControllers().AddJsonOptions(o => configureJson(o.JsonSerializerOptions));
                }
                static dynamic Services => null!;
            }
            """);

        var (context, warnings) = JsonOptionsDetector.Detect(compilation);

        Assert.Equal(NamingConvention.SnakeCase, context.Rest.PropertyNaming);
        Assert.Equal(NamingConvention.SnakeCase, context.Rest.DefaultEnumNaming);
        Assert.True(context.Rest.StringEnumsEnabled);
        Assert.Single(warnings); // only the SignalR surface warns (no SignalR registration present)
    }

    // ── #186: a call is followed only when it goes to a method of the backend's source ──

    private const string UnrelatedAdd = """
        public sealed class Registry
        {
            private readonly System.Text.Json.JsonSerializerOptions _other = new();

            // Not what the lambda calls: Converters.Add is the framework's.
            public void Add()
            {
                _other.PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.SnakeCaseLower;
                _other.DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull;
                _other.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter(System.Text.Json.JsonNamingPolicy.SnakeCaseLower));
            }
        }

        public sealed class OwnConverter : System.Text.Json.Serialization.JsonConverter<int>
        {
            public override int Read(ref System.Text.Json.Utf8JsonReader reader, System.Type typeToConvert, System.Text.Json.JsonSerializerOptions options) => 0;
            public override void Write(System.Text.Json.Utf8JsonWriter writer, int value, System.Text.Json.JsonSerializerOptions options) { }
        }
        """;

    [Fact]
    public void A_Call_That_Binds_To_A_Framework_Method_Does_Not_Pull_In_A_Source_Method_Of_That_Name()
    {
        // o.JsonSerializerOptions.Converters.Add(…) binds to ICollection<JsonConverter>.Add, a
        // metadata symbol. The name fallback took every source method named Add for a helper.
        var compilation = CompilationFixture.Build("""
            using Microsoft.AspNetCore.Builder;
            using Microsoft.Extensions.DependencyInjection;

            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddControllers().AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new OwnConverter()));
            builder.Services.AddSignalR().AddJsonProtocol(o => o.PayloadSerializerOptions.Converters.Add(new OwnConverter()));
            builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new OwnConverter()));

            """ + UnrelatedAdd);
        // CS8805: top-level statements in a library, as in the other tests of this class.
        Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error && d.Id != "CS8805"));

        var (context, warnings) = JsonOptionsDetector.Detect(compilation);

        // The framework's defaults for a registration without a policy (ADR 0015), not the
        // settings of the unrelated method.
        Assert.Equal(NamingConvention.CamelCase, context.Rest.PropertyNaming);
        Assert.False(context.Rest.StringEnumsEnabled);
        Assert.Equal(IgnoreCondition.Never, context.Rest.DefaultIgnoreCondition);
        Assert.Equal(NamingConvention.CamelCase, context.SignalR.PropertyNaming);
        Assert.False(context.SignalR.StringEnumsEnabled);
        Assert.Empty(warnings);
    }

    [Fact]
    public void A_Call_That_Binds_To_A_Source_Method_Is_Still_Followed_Next_To_A_Framework_Call()
    {
        var compilation = CompilationFixture.Build("""
            using Microsoft.AspNetCore.Builder;
            using Microsoft.Extensions.DependencyInjection;
            using System.Text.Json;

            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddControllers().AddJsonOptions(o =>
            {
                o.JsonSerializerOptions.Converters.Add(new OwnConverter());
                Naming.Apply(o.JsonSerializerOptions);
            });

            public static class Naming
            {
                public static void Apply(JsonSerializerOptions o) => o.PropertyNamingPolicy = JsonNamingPolicy.KebabCaseLower;
            }

            """ + UnrelatedAdd);
        // CS8805: top-level statements in a library, as in the other tests of this class.
        Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error && d.Id != "CS8805"));

        var (context, _) = JsonOptionsDetector.Detect(compilation);

        Assert.Equal(NamingConvention.KebabCase, context.Rest.PropertyNaming);
        Assert.False(context.Rest.StringEnumsEnabled);
    }

    [Fact]
    public void A_Lambda_Valued_Variable_Is_Followed_Through_Its_Binding_And_Not_By_Its_Name()
    {
        // The call binds to the delegate's Invoke, a metadata symbol. The lambda it runs is the
        // one assigned to the variable that is called, not any variable of that name.
        var compilation = CompilationFixture.Build("""
            using System;
            using Microsoft.AspNetCore.Builder;
            using Microsoft.Extensions.DependencyInjection;
            using System.Text.Json;

            var builder = WebApplication.CreateBuilder(args);
            Action<JsonSerializerOptions> configure = o => o.PropertyNamingPolicy = JsonNamingPolicy.KebabCaseLower;
            builder.Services.AddControllers().AddJsonOptions(o => configure(o.JsonSerializerOptions));

            public static class Elsewhere
            {
                public static void Run()
                {
                    Action<JsonSerializerOptions> configure = o => o.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower;
                    configure(new JsonSerializerOptions());
                }
            }
            """);
        // CS8805: top-level statements in a library, as in the other tests of this class.
        Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error && d.Id != "CS8805"));

        var (context, _) = JsonOptionsDetector.Detect(compilation);

        Assert.Equal(NamingConvention.KebabCase, context.Rest.PropertyNaming);
    }
}
