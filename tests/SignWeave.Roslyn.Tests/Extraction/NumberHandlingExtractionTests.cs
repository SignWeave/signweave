using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #293, ADR 0042: how the server writes a field's numbers, from <c>[JsonNumberHandling]</c> on
/// the property, else on the record (not inherited), else from the options. Only what changes
/// what is written counts: <c>AllowReadingFromString</c>, the web default, changes nothing.
/// </summary>
public sealed class NumberHandlingExtractionTests
{
    private const string Types = """
        public class Reading
        {
            [JsonNumberHandling(JsonNumberHandling.WriteAsString)] public int Count { get; set; }
            [JsonNumberHandling(JsonNumberHandling.AllowNamedFloatingPointLiterals)] public double Ratio { get; set; }
            [JsonNumberHandling(JsonNumberHandling.AllowNamedFloatingPointLiterals)] public int Whole { get; set; }
            [JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] public int Lenient { get; set; }
            [JsonNumberHandling(JsonNumberHandling.WriteAsString)] public List<int> Ids { get; set; } = [];
            public int Plain { get; set; }
            public double Level { get; set; }
            public string Name { get; set; } = "";
            public Dictionary<string, decimal> Prices { get; set; } = [];
        }

        [JsonNumberHandling(JsonNumberHandling.WriteAsString)]
        public class Totals
        {
            public decimal Sum { get; set; }
            [JsonNumberHandling(JsonNumberHandling.Strict)] public int Kept { get; set; }
            public Reading Inner { get; set; } = new();
        }

        public sealed class TotalsWithout : Totals { public int Own { get; set; } }

        public class Holder { public List<Totals> All { get; set; } = []; public TotalsWithout Derived { get; set; } = new(); }
        """;

    private static ExtractionResult Extract(string options, string target = "typescript")
    {
        var compilation = CompilationFixture.Build($$"""
            using System.Collections.Generic;
            using System.Text.Json.Serialization;
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.Extensions.DependencyInjection;

            namespace Test;

            {{Types}}

            public static class Startup
            {
                public static void Configure(IServiceCollection services, JsonNumberHandling handling)
                    => services.AddControllers().AddJsonOptions(o => { {{options}} });
            }

            [ApiController, Route("readings")]
            public sealed class ReadingsController : ControllerBase
            {
                [HttpGet] public ActionResult<Holder> Get() => default!;
                [HttpGet("problem")] public ActionResult<ProblemDetails> Problem() => default!;
            }
            """);
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));
        return SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Test",
            Target = target,
        });
    }

    private static string[] Formats(ExtractionResult result, string record)
        => result.Model.Types.OfType<RecordType>().Single(t => t.Name == record).Fields
            .Select(f => $"{f.Name} {f.NumberFormat}")
            .ToArray();

    [Fact]
    public void The_Attributes_Say_How_A_Fields_Numbers_Are_Written()
    {
        var result = Extract("");

        Assert.Equal(
            [
                "Count String",
                "Ratio NamedFloatingPointLiterals",
                // Named literals are about float and double only; reading from strings changes nothing written.
                "Whole Number", "Lenient Number",
                "Ids String", "Plain Number", "Level Number", "Name Number", "Prices Number",
            ],
            Formats(result, "Reading"));
        // On the type: its numbers, not one with Strict, not those of another type.
        Assert.Equal(["Sum String", "Kept Number", "Inner Number"], Formats(result, "Totals"));
        Assert.Equal(NumberWireFormat.Number, result.Model.Serialization.Rest.NumberFormat);
    }

    [Fact]
    public void A_Derived_Type_Without_The_Attribute_Has_Its_Inherited_Numbers_As_Numbers()
    {
        var result = Extract("");

        // The attribute is not inherited: Sum is redeclared for the derived type, with numbers.
        Assert.Equal(["Sum Number", "Own Number"], Formats(result, "TotalsWithout"));
    }

    [Fact]
    public void The_Options_Say_How_Every_Other_Number_Is_Written()
    {
        var result = Extract("o.JsonSerializerOptions.NumberHandling = JsonNumberHandling.WriteAsString | JsonNumberHandling.AllowNamedFloatingPointLiterals;");

        Assert.Equal(NumberWireFormat.String | NumberWireFormat.NamedFloatingPointLiterals, result.Model.Serialization.Rest.NumberFormat);
        Assert.Equal(
            [
                "Count String", "Ratio NamedFloatingPointLiterals", "Whole Number", "Lenient Number", "Ids String",
                // An int has no named literals; a dictionary's values are numbers, its keys are not.
                "Plain String", "Level String, NamedFloatingPointLiterals", "Name Number", "Prices String",
            ],
            Formats(result, "Reading"));
        // ProblemDetails is written with the same options.
        Assert.Contains("Status String", Formats(result, "ProblemDetails"));
    }

    [Fact]
    public void The_Web_Default_Reading_From_Strings_Changes_Nothing()
    {
        var result = Extract("o.JsonSerializerOptions.NumberHandling = JsonNumberHandling.AllowReadingFromString;");

        Assert.Equal(NumberWireFormat.Number, result.Model.Serialization.Rest.NumberFormat);
        Assert.Contains("Plain Number", Formats(result, "Reading"));
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SW1004");
    }

    [Fact]
    public void A_NumberHandling_That_Is_No_Member_Is_Reported()
    {
        var result = Extract("o.JsonSerializerOptions.NumberHandling = handling;");

        Assert.Equal(NumberWireFormat.Number, result.Model.Serialization.Rest.NumberFormat);
        Assert.Contains(result.Diagnostics, d => d.Code == "SW1004" && d.Message.Contains("NumberHandling", StringComparison.Ordinal));
    }

    [Fact]
    public void A_Type_Whose_Numbers_REST_And_The_Hubs_Write_Otherwise_Is_Reported_Where_A_Hub_Reaches_It()
    {
        var compilation = CompilationFixture.Build("""
            using System.Text.Json.Serialization;
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.AspNetCore.SignalR;
            using Microsoft.Extensions.DependencyInjection;

            namespace Test;

            public sealed class Pos { public int X { get; set; } }

            public static class Startup
            {
                public static void Configure(IServiceCollection services)
                {
                    services.AddControllers();
                    services.AddSignalR().AddJsonProtocol(o => o.PayloadSerializerOptions.NumberHandling = JsonNumberHandling.WriteAsString);
                }
            }

            [ApiController, Route("pos")]
            public sealed class PosController : ControllerBase
            {
                [HttpGet] public ActionResult<Pos> Get() => default!;
            }

            public sealed class PosHub : Hub
            {
                public Pos Echo(Pos pos) => pos;
            }
            """);
        var result = SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Test",
            Target = "typescript",
        });

        Assert.Equal(NumberWireFormat.String, result.Model.Serialization.SignalR.NumberFormat);
        var reported = Assert.Single(result.Diagnostics, d => d.Code == "SW3022");
        Assert.Equal("PosHub.Echo", reported.Subject);
        Assert.Contains("'x' has numbers for REST and numbers as strings for hubs", reported.Message, StringComparison.Ordinal);
    }
}
