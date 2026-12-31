using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #165, for the TypeScript family: what of a backend's XML docs reaches the JSDoc of
/// <c>schema.ts</c>. The summary of a positional record's property is the <c>&lt;param&gt;</c> of the
/// record's doc comment; <c>&lt;inheritdoc/&gt;</c> takes the doc of what a member overrides or
/// implements; the members of an enum written as names, which become a union of strings, are
/// listed in the type's doc; <c>*/</c> cannot end the comment; line breaks are spaces. The
/// <c>&lt;param&gt;</c> of a query or header value is on its member of the method's params object
/// (#413, ADR 0044).
/// </summary>
public sealed class DocCommentTests
{
    private const string Source = """
        using Microsoft.AspNetCore.Mvc;
        using System.Text.Json.Serialization;

        namespace Backend;

        /// <summary>A note:
        /// <list type="bullet"><item><description>short,</description></item><item><description>kept.</description></item></list>
        /// </summary>
        /// <param name="Title">The title, not a */ comment end.</param>
        public sealed record Note(string Title, Mood Mood, Size Size);

        /// <summary>How a note reads.</summary>
        [JsonConverter(typeof(JsonStringEnumConverter))]
        public enum Mood
        {
            /// <summary>Bright &amp; light, not a */ comment end.</summary>
            Happy,
            Plain,
            /// <summary>
            /// Dark,
            /// and heavy.
            /// </summary>
            Gloomy,
        }

        public enum Size
        {
            /// <summary>A small note.</summary>
            Small,
            Large,
        }

        public abstract class Named
        {
            /// <summary>The name to show.</summary>
            public abstract string Name { get; set; }
        }

        /// <inheritdoc/>
        public sealed class Tag : Named
        {
            /// <inheritdoc/>
            public override string Name { get; set; } = "";
        }

        /// <summary>Something with a name.</summary>
        public class Thing { }

        /// <inheritdoc/>
        public sealed class Gadget : Thing { public int Id { get; set; } }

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
            [HttpGet("tag")] public Tag GetTag() => default!;
            [HttpGet("gadget")] public Gadget GetGadget() => default!;

            /// <summary>The things of a page.</summary>
            /// <param name="page">The page, not a */ comment end,
            /// from <c>1</c>.</param>
            /// <param name="tenant">Whose things, see <see cref="Tag"/>.</param>
            [HttpGet("list")] public Note[] List(int page = 1, string? order = null, [FromHeader(Name = "X-Tenant")] string? tenant = null) => default!;
        }
        """;

    private static readonly Lazy<IReadOnlyList<(string RelativePath, string Contents)>> Files = new(() =>
        RecordedRequests.Generate(InlineBackend.Compile(Source)).Select(f => (f.RelativePath, f.Contents)).ToList());

    private static string Schema => Files.Value.Single(f => f.RelativePath == "schema.ts").Contents;

    [Fact]
    public void A_Positional_Property_Has_The_Param_Of_Its_Record_With_The_Comment_End_Defused()
    {
        Assert.Contains("    /** The title, not a *\\/ comment end. */\n    Title: string;", Schema, StringComparison.Ordinal);
    }

    [Fact]
    public void Inheritdoc_Takes_The_Doc_Of_The_Overridden_Member_And_Of_The_Base_Type()
    {
        Assert.Contains("    /** The name to show. */\n    Name: string;", Schema, StringComparison.Ordinal);
        Assert.Contains("/** Something with a name. */\nexport interface Gadget", Schema, StringComparison.Ordinal);
    }

    [Fact]
    public void The_Members_Of_A_String_Union_Are_Listed_In_The_Doc_Of_The_Type()
    {
        Assert.Contains("""
            /**
             * How a note reads.
             * - `"Happy"`: Bright & light, not a *\/ comment end.
             * - `"Gloomy"`: Dark, and heavy.
             */
            export type Mood = "Happy" | "Plain" | "Gloomy";
            """.Replace("\r\n", "\n", StringComparison.Ordinal), Schema, StringComparison.Ordinal);
    }

    [Fact]
    public void The_Items_Of_A_List_Are_Lines_Of_Their_Own()
    {
        Assert.Contains("/**\n * A note:\n * - short,\n * - kept.\n */\nexport interface Note", Schema, StringComparison.Ordinal);
    }

    [Fact]
    public void A_Member_Of_A_Const_Object_Has_Its_Own_Doc()
    {
        Assert.Contains("    /** A small note. */\n    Small: 0,", Schema, StringComparison.Ordinal);
    }

    [Fact]
    public void Whitespace_Between_Two_Inline_Elements_Is_Kept()
    {
        // #187: "404Account not found"; the second pair stands across a line break and its "///".
        Assert.Contains(
            "/** A body; 404 Account not found for an unknown account, 404 Item not found for an unknown item. */\nexport interface Adjacent",
            Schema, StringComparison.Ordinal);
    }

    [Fact]
    public void Whitespace_Between_Two_References_Is_Kept()
    {
        var client = Files.Value.Single(f => f.RelativePath == "rest-client.ts").Contents;

        Assert.Contains("Reads `id` `name` as `Adjacent` `Note`, `null` `true`.", client, StringComparison.Ordinal);
    }

    [Fact]
    public void A_Member_Of_A_Params_Object_Has_The_Param_Of_Its_Parameter()
    {
        var client = Files.Value.Single(f => f.RelativePath == "rest-client.ts").Contents;

        Assert.Contains("""
            /** The query and header values client.rest.things.list takes. */
            export interface ThingsListParams {
                /** The page, not a *\/ comment end, from 1. */
                page?: number | undefined;
                order?: string | null | undefined;
                /** Whose things, see `Tag`. */
                tenant?: string | null | undefined;
            }

            """.Replace("\r\n", "\n", StringComparison.Ordinal), client, StringComparison.Ordinal);
    }

    [TypeScriptFact]
    public void The_Schema_Type_Checks()
    {
        TypeScriptCheck.AssertTypeChecks(Files.Value);
    }
}
