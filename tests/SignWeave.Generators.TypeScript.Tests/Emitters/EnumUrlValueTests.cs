using SignWeave.Generators.TypeScript.Tests.Fixtures;
using SignWeave.Roslyn.Extraction;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Emitters;

/// <summary>
/// #163, ADR 0029: which enums get a lookup of their C# member names, and what it contains. The
/// backend has no enum converter in its options, so an enum is a number unless its type says
/// otherwise. <c>EnumUrlValueRoundTripTests</c> takes the values to a model binder.
/// </summary>
public sealed class EnumUrlValueTests
{
    private static readonly Lazy<IReadOnlyList<EmittedFile>> Files = new(Generate);

    private static IReadOnlyList<EmittedFile> Generate()
    {
        var compilation = SourceCompilation.Build("""
            using System;
            using System.Text.Json.Serialization;
            using Microsoft.AspNetCore.Mvc;

            namespace MyApp;

            // A number on the wire.
            public enum Priority { Low = 1, High = 5, Urgent = 5 }

            // A string on the wire, as written: the wire name is the member name.
            [JsonConverter(typeof(JsonStringEnumConverter))]
            public enum Colour { Red, Green }

            // As written, but for one member.
            [JsonConverter(typeof(JsonStringEnumConverter))]
            public enum Shape { Round, [JsonStringEnumMemberName("four-sided")] Square }

            // Only ever in a body.
            public enum Mood { Calm = 1 }

            public sealed record Item(Mood Mood);

            [ApiController, Route("items")]
            public sealed class ItemsController : ControllerBase
            {
                [HttpGet("p/{priority}")] public ActionResult<Item> ByPriority(Priority priority, [FromQuery] Priority? other = null, [FromQuery] Priority[]? list = null) => default!;
                [HttpGet("o/{priority?}")] public ActionResult<Item> ByOptionalPriority(Priority? priority = null) => default!;
                [HttpGet("c/{colour}")] public ActionResult<Item> ByColour(Colour colour, [FromQuery] Colour[]? list = null) => default!;
                [HttpGet("s/{shape}")] public ActionResult<Item> ByShape(Shape shape, [FromQuery] Shape? other = null) => default!;
                [HttpGet("n")] public ActionResult<Item> Named([FromQuery] Shape __ShapeMemberNames) => default!;
            }
            """);
        var model = SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "MyApp",
            Target = "typescript",
        }).Model;
        return TypeScriptGenerator.Generate(model, new GeneratorOptions { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", EmitBanner = false });
    }

    private static string Client => Files.Value.First(f => f.RelativePath == "rest-client.ts").Contents;

    [Fact]
    public void An_Enum_The_Server_Writes_As_A_Number_Is_Looked_Up_By_Its_Number()
    {
        // Of two members with one number the first one names it, as in Enum.ToString().
        Assert.Contains("const __PriorityMemberNames: ReadonlyMap<unknown, string> = new Map<unknown, string>([[1, \"Low\"], [5, \"High\"]]);", Client);
        Assert.Contains("path: `/items/p/${pathSegment(\"priority\", __PriorityMemberNames.get(priority) ?? priority)}`,", Client);
        Assert.Contains("other: other == null ? undefined : __PriorityMemberNames.get(other) ?? String(other),", Client);
        Assert.Contains("list: list == null ? undefined : list.map((v) => __PriorityMemberNames.get(v) ?? String(v)),", Client);
        // Whether a segment has a value is asked of the value itself.
        Assert.Contains(
            "path: `/items/o${hasPathValue(priority) ? \"/\" + pathSegment(\"priority\", __PriorityMemberNames.get(priority) ?? priority) : \"\"}`,", Client);
    }

    [Fact]
    public void An_Enum_Whose_Wire_Names_Are_Its_Member_Names_Needs_No_Lookup()
    {
        Assert.DoesNotContain("__ColourMemberNames", Client);
        Assert.Contains("path: `/items/c/${pathSegment(\"colour\", colour)}`,", Client);
        Assert.Contains("list: list == null ? undefined : list.map((v) => String(v)),", Client);
    }

    [Fact]
    public void A_Lookup_Has_Only_The_Members_Whose_Wire_Name_Differs()
    {
        Assert.Contains("const __ShapeMemberNames: ReadonlyMap<unknown, string> = new Map<unknown, string>([[\"four-sided\", \"Square\"]]);", Client);
        Assert.Contains("other: other == null ? undefined : __ShapeMemberNames.get(other) ?? String(other),", Client);
    }

    [Fact]
    public void An_Enum_That_Is_Only_In_A_Body_Gets_No_Lookup()
        => Assert.DoesNotContain("__MoodMemberNames", Client);

    [Fact]
    public void A_Parameter_Named_Like_A_Lookup_Steps_Aside()
    {
        Assert.Contains("named(__ShapeMemberNames_: Shape): Promise<Item>;", Client);
        Assert.Contains("__ShapeMemberNames: __ShapeMemberNames_ == null ? undefined : __ShapeMemberNames.get(__ShapeMemberNames_) ?? String(__ShapeMemberNames_),", Client);
    }

    [TypeScriptFact]
    public void The_Client_Type_Checks()
    {
        // schema.ts declares an enum that is a number as a `const enum`, which the compiler
        // refuses under erasableSyntaxOnly. That is not what this test is about, so the enums
        // are made ambient declarations here, which that option allows.
        var files = Files.Value.Select(file => (file.RelativePath, file.Contents.Replace("export const enum", "export declare const enum")));

        TypeScriptCheck.AssertTypeChecks(files);
    }
}
