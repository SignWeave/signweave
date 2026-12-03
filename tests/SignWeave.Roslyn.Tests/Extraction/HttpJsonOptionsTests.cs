using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #138, ADR 0025: a controller action returning IResult (TypedResults, Results&lt;…&gt;) writes its
/// response with the HTTP JSON options (ConfigureHttpJsonOptions), everything else with
/// AddJsonOptions. When the two differ, SW1002 names the IResult operations whose responses won't
/// match the client.
/// </summary>
public sealed class HttpJsonOptionsTests
{
    private const string TypedAndClassic = """
        [HttpGet("typed")] public Results<Ok<Paint>, NotFound> Typed() => TypedResults.Ok(new Paint(Color.Red));
        [HttpGet("classic")] public ActionResult<Paint> Classic() => new Paint(Color.Red);
        [HttpDelete("{id}")] public NoContent Remove(int id) => TypedResults.NoContent();
        """;

    private static ExtractionResult Extract(string registration, string actions = TypedAndClassic)
    {
        var compilation = CompilationFixture.Build($$"""
            using System.Text.Json;
            using System.Text.Json.Serialization;
            using Microsoft.AspNetCore.Http;
            using Microsoft.AspNetCore.Http.HttpResults;
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.Extensions.DependencyInjection;

            namespace Test;

            public enum Color { Red, DarkBlue }
            public sealed record Paint(Color Color);

            public static class Json
            {
                public static void Configure(JsonSerializerOptions o) => o.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
            }

            public static class Startup
            {
                public static void Register(IServiceCollection services)
                {
                    {{registration}}
                }
            }

            [ApiController, Route("p")]
            public sealed class PaintsController : ControllerBase
            {
                {{actions}}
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

    private const string MvcOnly = "services.AddControllers().AddJsonOptions(o => Json.Configure(o.JsonSerializerOptions));";

    [Fact]
    public void Options_Set_Only_For_Mvc_Warn_For_IResult_Operations_With_A_Body()
    {
        var warning = Assert.Single(Extract(MvcOnly).Diagnostics, d => d.Code == "SW1002");

        Assert.Equal("serialization.rest", warning.Subject);
        Assert.Contains("Paints.Typed", warning.Message);
        Assert.DoesNotContain("Paints.Classic", warning.Message); // ActionResult<T> uses AddJsonOptions
        Assert.DoesNotContain("Paints.Remove", warning.Message);  // no body, nothing serialized
        Assert.Contains("enums are strings (CamelCase) via AddJsonOptions but numbers via the HTTP JSON options", warning.Message);
    }

    [Theory]
    [InlineData("services.ConfigureHttpJsonOptions(o => Json.Configure(o.SerializerOptions));")]
    [InlineData("services.Configure<Microsoft.AspNetCore.Http.Json.JsonOptions>(o => Json.Configure(o.SerializerOptions));")]
    [InlineData("services.PostConfigure<Microsoft.AspNetCore.Http.Json.JsonOptions>(o => Json.Configure(o.SerializerOptions));")]
    public void Both_Configured_From_One_Helper_Do_Not_Warn(string http)
    {
        Assert.DoesNotContain(Extract(MvcOnly + "\n" + http).Diagnostics, d => d.Code == "SW1002");
    }

    [Fact]
    public void Configuring_The_Mvc_Options_Type_Does_Not_Count_As_The_Http_Options()
    {
        var registration = MvcOnly + "\nservices.Configure<Microsoft.AspNetCore.Mvc.JsonOptions>(o => Json.Configure(o.JsonSerializerOptions));";

        Assert.Single(Extract(registration).Diagnostics, d => d.Code == "SW1002");
    }

    [Fact]
    public void Options_Set_Only_For_Http_Results_Warn_Too()
    {
        // Responses of the IResult action are strings, but the client (and every request body) uses numbers.
        var registration = "services.AddControllers();\nservices.ConfigureHttpJsonOptions(o => o.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower);";

        var warning = Assert.Single(Extract(registration).Diagnostics, d => d.Code == "SW1002");

        Assert.Contains("property names are CamelCase via AddJsonOptions but SnakeCase via the HTTP JSON options", warning.Message);
    }

    [Fact]
    public void A_Differing_Ignore_Condition_Warns_Too()
    {
        // ADR 0033: the client's types say which keys a response always has, from AddJsonOptions.
        var registration = "services.AddControllers();\nservices.ConfigureHttpJsonOptions(o => o.SerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull);";

        var warning = Assert.Single(Extract(registration).Diagnostics, d => d.Code == "SW1002");

        Assert.Contains("the ignore condition is Never via AddJsonOptions but WhenWritingNull via the HTTP JSON options", warning.Message);
    }

    // ADR 0042: which members are on the wire. IResult responses are typed with AddJsonOptions,
    // like their names and enums, and the difference is named.
    [Theory]
    [InlineData("IncludeFields")]
    [InlineData("IgnoreReadOnlyFields")]
    [InlineData("IgnoreReadOnlyProperties")]
    public void A_Differing_Member_Setting_Warns_Too(string setting)
    {
        var registration = $"services.AddControllers().AddJsonOptions(o => o.JsonSerializerOptions.{setting} = true);";

        var warning = Assert.Single(Extract(registration).Diagnostics, d => d.Code == "SW1002");

        Assert.Contains($"{setting} is true via AddJsonOptions but false via the HTTP JSON options", warning.Message);
    }

    // ADR 0042: IResult responses write numbers with the HTTP JSON options (measured), and the
    // client has them as AddJsonOptions writes them, so a difference is named.
    [Fact]
    public void A_Differing_Number_Handling_Warns_Too()
    {
        const string registration = "services.AddControllers().AddJsonOptions(o => o.JsonSerializerOptions.NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.WriteAsString);";

        var warning = Assert.Single(Extract(registration).Diagnostics, d => d.Code == "SW1002");

        Assert.Contains("numbers are written as strings via AddJsonOptions but as numbers via the HTTP JSON options", warning.Message);
    }

    [Fact]
    public void Reading_Numbers_From_Strings_Is_No_Difference()
    {
        // AllowReadingFromString changes only what is read: the web default of the HTTP JSON options.
        const string registration = "services.AddControllers().AddJsonOptions(o => o.JsonSerializerOptions.NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.Strict);";

        Assert.DoesNotContain(Extract(registration).Diagnostics, d => d.Code == "SW1002");
    }

    [Fact]
    public void Differing_Options_Without_IResult_Operations_Do_Not_Warn()
    {
        var actions = """[HttpGet("classic")] public ActionResult<Paint> Classic() => new Paint(Color.Red);""";

        Assert.DoesNotContain(Extract(MvcOnly, actions).Diagnostics, d => d.Code == "SW1002");
    }

    [Fact]
    public void Without_A_Rest_Registration_Only_SW1001_Is_Reported()
    {
        var diagnostics = Extract("// no AddControllers").Diagnostics;

        Assert.DoesNotContain(diagnostics, d => d.Code == "SW1002");
        Assert.Contains(diagnostics, d => d.Code == "SW1001" && d.Subject == "serialization.rest");
    }
}
