using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #144: a summary is flattened to plain text with the same rules at every depth, so a
/// <c>&lt;see cref&gt;</c> inside <c>&lt;b&gt;</c> or <c>&lt;para&gt;</c> keeps its content, and crefs
/// read as names rather than documentation IDs.
/// </summary>
public sealed class XmlDocReaderTests
{
    private const string Source = """
        using Microsoft.AspNetCore.Mvc;
        namespace Test;

        public enum Kind { A, B }
        public sealed record Outcome(Kind Kind);

        /// <summary>Billing &amp; Shipping: the TS Results&lt;&gt; union.</summary>
        public sealed record Escaped(int Id);

        /// <summary>One body <b>discriminated by <see cref="Outcome.Kind"/></b>, not <see cref="Outcome"/>;
        /// <see langword="null"/> means none.</summary>
        public sealed record Nested(int Id);

        [ApiController, Route("d")]
        public sealed class DocsController : ControllerBase
        {
            /// <summary>Gets <paramref name="id"/> as <c>200</c>.<para>See <see cref="Outcome(Kind)"/> and <see cref="Get(int)"/>.</para></summary>
            [HttpGet("{id}")] public ActionResult<Nested> Get(int id) => default!;
            [HttpGet("e")] public ActionResult<Escaped> GetEscaped() => default!;
        }
        """;

    private static Model Extract()
    {
        var compilation = CompilationFixture.Build(Source);
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));
        return SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Test",
            Target = "dotnet",
        }).Model;
    }

    private static string? DocOf(Model model, string type) => model.Types.Single(t => t.Id.Value == $"Test.{type}").XmlDoc;

    [Fact]
    public void Entities_Are_Decoded_To_Plain_Text()
    {
        Assert.Equal("Billing & Shipping: the TS Results<> union.", DocOf(Extract(), "Escaped"));
    }

    [Fact]
    public void Inline_Elements_Keep_Their_Content_At_Any_Depth()
    {
        Assert.Equal("One body discriminated by `Outcome.Kind`, not `Outcome`; `null` means none.", DocOf(Extract(), "Nested"));
    }

    [Fact]
    public void Paragraphs_Are_Separated_And_Crefs_Read_As_Names()
    {
        var get = Extract().Rest.Single().Operations.Single(o => o.Name == "Get");

        Assert.Equal("Gets `id` as 200. See `Outcome` and `DocsController.Get`.", get.XmlDoc);
    }
}
