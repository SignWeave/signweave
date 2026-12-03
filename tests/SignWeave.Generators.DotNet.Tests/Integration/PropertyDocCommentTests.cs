using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #165: the summary of a backend type's property is the doc comment of the generated record's
/// member: a <c>&lt;param&gt;</c> of the record's doc comment, which the compiler gives the
/// property the positional parameter declares. The generated project writes a documentation
/// file, so a doc comment that is not well formed or a <c>&lt;param&gt;</c> for one parameter and
/// not for another would be warnings there (CS1570, CS1572, CS1573); the test compiles the
/// contracts with documentation diagnostics on and reads the documentation back.
/// </summary>
public sealed class PropertyDocCommentTests
{
    private const string Source = """
        using Microsoft.AspNetCore.Mvc;

        namespace Backend;

        /// <summary>A note.</summary>
        /// <param name="Title">The title &amp; the &lt;subtitle&gt;.</param>
        public sealed record Note(string Title, int Pages);

        /// <summary>The sizes:
        /// <list type="bullet"><item><description>small &amp; light,</description></item><item><description>large.</description></item></list>
        /// </summary>
        public sealed record Sizes(int Count);

        public class Card
        {
            /// <summary>
            /// The front,
            /// over two lines.
            /// </summary>
            public string Front { get; set; } = "";

            public string Back { get; set; } = "";
        }

        public abstract class Named
        {
            /// <summary>The name to show.</summary>
            public abstract string Name { get; set; }
        }

        public interface IHasCode
        {
            /// <summary>The code of the tag.</summary>
            string Code { get; }
        }

        /// <summary>A tag.</summary>
        public sealed class Tag : Named, IHasCode
        {
            /// <inheritdoc/>
            public override string Name { get; set; } = "";

            /// <inheritdoc/>
            public string Code { get; set; } = "";
        }

        /// <summary>A body; <c>404</c> <c>Account not found</c> for an unknown account, <c>404</c>
        /// <c>Item not found</c> for an unknown item.</summary>
        public sealed record Adjacent(int Id);

        [ApiController, Route("api")]
        public sealed class ThingsController : ControllerBase
        {
            /// <summary>Reads <paramref name="id"/> <paramref name="name"/> as <see cref="Adjacent"/> <see cref="Note"/>,
            /// <see langword="null"/> <see langword="true"/>.</summary>
            [HttpGet("adjacent/{id}")] public Adjacent GetAdjacent(int id, string name) => default!;
            [HttpGet("note")] public Note GetNote() => default!;
            [HttpGet("sizes")] public Sizes GetSizes() => default!;
            [HttpGet("card")] public Card GetCard() => default!;
            [HttpGet("tag")] public Tag GetTag() => default!;
        }
        """;

    private static readonly Lazy<InlineDotNetClient> Client = new(() => InlineDotNetClient.Generate(Source));

    private static string Contracts => Client.Value.Files.Single(f => f.RelativePath == "Contracts.cs").Contents.Replace("\r\n", "\n", StringComparison.Ordinal);

    [Fact]
    public void A_Property_Summary_Is_A_Param_Of_The_Record_And_Every_Parameter_Has_One()
    {
        Assert.Contains("""
            /// <summary>A note.</summary>
            /// <param name="Title">The title &amp; the &lt;subtitle&gt;.</param>
            /// <param name="Pages"></param>
            """, Contracts, StringComparison.Ordinal);
        Assert.Contains("""
            /// <param name="Front">The front, over two lines.</param>
            /// <param name="Back"></param>
            """, Contracts, StringComparison.Ordinal);
    }

    [Fact]
    public void An_Inherited_Summary_Is_Read_Where_The_Property_Says_Inheritdoc()
    {
        Assert.Contains("/// <param name=\"Name\">The name to show.</param>", Contracts, StringComparison.Ordinal);
        Assert.Contains("/// <param name=\"Code\">The code of the tag.</param>", Contracts, StringComparison.Ordinal);
    }

    [Fact]
    public void A_List_Stays_A_List()
    {
        Assert.Contains(
            "/// <summary>\n/// The sizes:\n/// <list type=\"bullet\">\n/// <item><description>small &amp; light,</description></item>\n/// <item><description>large.</description></item>\n/// </list>\n/// </summary>\npublic sealed record Sizes",
            Contracts, StringComparison.Ordinal);
    }

    [Fact]
    public void Whitespace_Between_Two_Inline_Elements_Is_Kept()
    {
        // #187: "404Account not found"; the second pair stands across a line break and its "///".
        Assert.Contains(
            "/// <summary>A body; 404 Account not found for an unknown account, 404 Item not found for an unknown item.</summary>\npublic sealed record Adjacent",
            Contracts, StringComparison.Ordinal);
    }

    [Fact]
    public void Whitespace_Between_Two_References_Is_Kept()
    {
        var clients = Client.Value.Files.Single(f => f.RelativePath == "Rest/RestClients.cs").Contents;

        Assert.Contains("Reads `id` `name` as `Adjacent` `Note`, `null` `true`.", clients, StringComparison.Ordinal);
    }

    [Fact]
    public void The_Compiler_Gives_Each_Property_Its_Summary_Without_A_Warning()
    {
        var tree = CSharpSyntaxTree.ParseText(Contracts, new CSharpParseOptions(LanguageVersion.CSharp12, DocumentationMode.Diagnose));
        var compilation = CSharpCompilation.Create(
            "Docs",
            [tree],
            ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
                .Where(p => Path.GetFileName(p) is var n && (n.StartsWith("System.", StringComparison.Ordinal) || n is "netstandard.dll" or "mscorlib.dll"))
                .Select(p => MetadataReference.CreateFromFile(p)),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

        var docWarnings = compilation.GetDiagnostics().Where(d => d.Id is "CS1570" or "CS1572" or "CS1573" or "CS1574" or "CS1587").ToList();
        Assert.True(docWarnings.Count == 0, string.Join("\n", docWarnings));

        var title = compilation.GetTypeByMetadataName("Backend.Client.Contracts.Note")!.GetMembers("Title").OfType<IPropertySymbol>().Single();
        Assert.Contains("The title &amp; the &lt;subtitle&gt;.", title.GetDocumentationCommentXml(), StringComparison.Ordinal);
    }
}
