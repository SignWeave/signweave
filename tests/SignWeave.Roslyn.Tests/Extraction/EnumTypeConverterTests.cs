using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #311: an enum with a <c>[TypeConverter]</c> of its own gets <c>SW2026</c> wherever model
/// binding reads it through the converter, once per place: not in a JSON body, and not for the
/// framework's <c>EnumConverter</c>, which reads the member name and the number as without it.
/// </summary>
public sealed class EnumTypeConverterTests
{
    private const string Source = """
        using System.Collections.Generic;
        using System.ComponentModel;
        using Microsoft.AspNetCore.Mvc;
        namespace Test;

        public sealed class ShadeConverter : EnumConverter { public ShadeConverter() : base(typeof(Shade)) { } }
        [TypeConverter(typeof(ShadeConverter))] public enum Shade { Light, Dark }
        [TypeConverter("Test.ShadeConverter, Test")] public enum Tone { Soft, Loud }
        [TypeConverter(typeof(EnumConverter))] public enum Plain { A, B }
        public enum Bare { A, B }
        public sealed class Inner { public Shade H { get; set; } public Plain P { get; set; } public Shade Fixed { get; } }
        public sealed class Search
        {
            public Inner In { get; set; } = new();
            public Dictionary<string, Shade>? Map { get; set; }
            public Dictionary<Shade, string>? ByShade { get; set; }
            public Bare B { get; set; }
        }
        public sealed class Body { public Shade H { get; set; } }

        [ApiController, Route("api/s")]
        public class SController : ControllerBase
        {
            [HttpGet("{h}")] public string Route(Shade h, [FromHeader] Tone t, [FromQuery] List<Shade> list, [FromQuery] Plain p) => "";
            [HttpGet] public string Find([FromQuery] Search s) => "";
            [HttpPost("form")] public string Form([FromForm] Inner form) => "";
            [HttpPost("nested")] public string Nested([FromForm] Search search) => "";
            [HttpPost] public string Json(Body body) => "";
        }
        """;

    [Fact]
    // Each place is named by the key the request sends the value under. A dictionary warns for
    // its keys as for its values; a member without a setter is never bound, so it gets no warning.
    public void An_Enum_With_A_Type_Converter_Of_Its_Own_Is_Warned_About_At_Each_Place_Model_Binding_Reads_It()
    {
        var compilation = CompilationFixture.Build(Source);
        Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error));
        var result = SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Test",
            Target = "typescript",
        });

        Assert.Equal(
            [
                "S.Find 'ByShade' Test.ShadeConverter",
                "S.Find 'In.H' Test.ShadeConverter",
                "S.Find 'Map' Test.ShadeConverter",
                "S.Form 'h' Test.ShadeConverter",
                "S.Nested 'byShade' Test.ShadeConverter",
                "S.Nested 'in.H' Test.ShadeConverter",
                "S.Nested 'map' Test.ShadeConverter",
                "S.Route 'h' Test.ShadeConverter",
                "S.Route 'list' Test.ShadeConverter",
                "S.Route 't' Test.ShadeConverter",
            ],
            result.Diagnostics.Where(d => d.Code == "SW2026")
                .Select(d => $"{d.Subject} '{d.Message.Split('\'')[1]}' {d.Message.Split('\'')[3]}")
                .Order(StringComparer.Ordinal));
    }
}
