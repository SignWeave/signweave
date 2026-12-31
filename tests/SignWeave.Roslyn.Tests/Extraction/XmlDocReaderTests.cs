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

        /// <summary>The kinds:
        /// <list type="bullet">
        ///   <item><description>one,</description></item>
        ///   <item><term>two</term><description>the second.</description></item>
        /// </list>
        /// Nothing else.</summary>
        public sealed record Listed(int Id);

        /// <summary>A body; <c>404</c> <c>Account not found</c> for an unknown account, <c>404</c>
        /// <c>Item not found</c> for an unknown item.</summary>
        public sealed record Adjacent(int Id);

        /// <summary>A page of <typeparamref name="T"/> <c>items</c>.</summary>
        public sealed record Page<T>(T Item);

        [ApiController, Route("d")]
        public sealed class DocsController : ControllerBase
        {
            /// <summary>Gets <paramref name="id"/> as <c>200</c>.<para>See <see cref="Outcome(Kind)"/> and <see cref="Get(int)"/>.</para></summary>
            [HttpGet("{id}")] public ActionResult<Nested> Get(int id) => default!;
            [HttpGet("e")] public ActionResult<Escaped> GetEscaped() => default!;
            [HttpGet("l")] public ActionResult<Listed> GetListed() => default!;

            /// <summary>Reads <paramref name="id"/> <paramref name="name"/>, <see cref="Outcome"/> <see cref="Kind"/>,
            /// <see langword="null"/> <see langword="true"/> and more.</summary>
            [HttpGet("a")] public ActionResult<Page<Adjacent>> GetAdjacent(int id, string name) => default!;

            /// <param name="page">The page, from <c>1</c>, as in
            /// <see cref="Get(int)"/>.</param>
            /// <param name="order"></param>
            /// <param name="gone">A parameter the action no longer has.</param>
            [HttpGet("p")] public ActionResult<Nested> GetPage(int page = 1, string? order = null, string? search = null) => default!;
        }

        public interface IFinder
        {
            /// <summary>Finds.</summary>
            /// <param name="text">What to look for.</param>
            /// <param name="limit">How many at most.</param>
            ActionResult<Nested> Find(string text, int limit);
        }

        [ApiController, Route("f")]
        public sealed class FinderController : ControllerBase, IFinder
        {
            /// <inheritdoc/>
            /// <param name="max">At most so many.</param>
            [HttpGet] public ActionResult<Nested> Find([FromQuery] string term, [FromQuery] int max) => default!;
        }
        """;

    private static Model Extract()
    {
        var compilation = CompilationFixture.Build(Source);
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));
        return SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Test",
            Target = "dotnet",
        }).Model;
    }

    private static RestResource Docs(Model model) => model.Rest.Single(r => r.Name == "Docs");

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
        var get = Docs(Extract()).Operations.Single(o => o.Name == "Get");

        Assert.Equal("Gets `id` as 200. See `Outcome` and `DocsController.Get`.", get.XmlDoc);
    }

    [Fact]
    public void The_Items_Of_A_List_Are_Lines_Of_Their_Own()
    {
        // #165: they were glued together ("one,twothe second.").
        Assert.Equal("The kinds:\n- one,\n- two: the second.\nNothing else.", DocOf(Extract(), "Listed"));
    }

    [Fact]
    public void Whitespace_Between_Two_Inline_Elements_Is_One_Space()
    {
        // #187: it was dropped, "404Account not found"; also across a line break and its "///".
        Assert.Equal(
            "A body; 404 Account not found for an unknown account, 404 Item not found for an unknown item.",
            DocOf(Extract(), "Adjacent"));
    }

    [Fact]
    public void Whitespace_Between_References_Is_One_Space()
    {
        var get = Docs(Extract()).Operations.Single(o => o.Name == "GetAdjacent");

        Assert.Equal("Reads `id` `name`, `Outcome` `Kind`, `null` `true` and more.", get.XmlDoc);
        Assert.Equal("A page of `T` items.", Extract().Types.Single(t => t.Id.Value.StartsWith("Test.Page", StringComparison.Ordinal)).XmlDoc);
    }

    [Fact]
    public void A_Parameter_Has_The_Text_Of_Its_Param_Element()
    {
        // #413, ADR 0044.
        var page = Docs(Extract()).Operations.Single(o => o.Name == "GetPage");

        Assert.Equal("The page, from 1, as in `DocsController.Get`.", page.Parameters.Single(p => p.Name == "page").XmlDoc);
        // An element without text, and none.
        Assert.Null(page.Parameters.Single(p => p.Name == "order").XmlDoc);
        Assert.Null(page.Parameters.Single(p => p.Name == "search").XmlDoc);
    }

    [Fact]
    public void Inheritdoc_Takes_The_Param_In_The_Same_Place_And_An_Own_One_Wins()
    {
        // The interface calls the first parameter text, the action term.
        var find = Extract().Rest.Single(r => r.Name == "Finder").Operations.Single();

        Assert.Equal("What to look for.", find.Parameters.Single(p => p.Name == "term").XmlDoc);
        Assert.Equal("At most so many.", find.Parameters.Single(p => p.Name == "max").XmlDoc);
    }
}
