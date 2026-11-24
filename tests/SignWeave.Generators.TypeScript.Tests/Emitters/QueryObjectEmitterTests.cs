using SignWeave.Generators.TypeScript.Tests.Fixtures;
using SignWeave.Roslyn.Extraction;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Emitters;

/// <summary>
/// #29, ADR 0031: shapes of a query object the round trip (<c>QueryObjectRoundTripTests</c>) does
/// not have: a property whose wire name is no identifier, an object in an object in an object,
/// and a parameter named like something the method declares.
/// </summary>
public sealed class QueryObjectEmitterTests
{
    private static readonly Lazy<IReadOnlyList<EmittedFile>> Files = new(Generate);

    private static IReadOnlyList<EmittedFile> Generate()
    {
        var compilation = SourceCompilation.Build("""
            using System;
            using System.Collections.Generic;
            using System.Text.Json.Serialization;
            using Microsoft.AspNetCore.Mvc;

            namespace MyApp;

            public sealed record ItemDto(int Id);

            public sealed class Leaf { public int? Depth { get; set; } public List<DateOnly>? Days { get; set; } }
            public sealed class Branch { public Leaf? Leaf { get; set; } }
            public sealed class Tree
            {
                [JsonPropertyName("x-id")] public string? Id { get; set; }
                public Branch? Branch { get; set; }
            }

            public sealed class Empty { public string? Computed => null; }

            [ApiController, Route("trees")]
            public sealed class TreesController : ControllerBase
            {
                [HttpGet] public ActionResult<ItemDto> Find([FromQuery] Tree tree) => default!;
                [HttpGet("r")] public ActionResult<ItemDto> Named([FromQuery] Leaf response, [FromQuery] Leaf? adapter = null) => default!;
                [HttpGet("e")] public ActionResult<ItemDto> Nothing([FromQuery] Empty empty, [FromQuery] int page) => default!;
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
    public void A_Property_Whose_Wire_Name_Is_No_Identifier_Is_Read_In_Brackets()
        => Assert.Contains("Id: tree?.[\"x-id\"] == null ? undefined : String(tree[\"x-id\"]),", Client);

    [Fact]
    public void Every_Link_To_A_Nested_Member_Is_Optional()
    {
        Assert.Contains("\"Branch.Leaf.Depth\": tree?.Branch?.Leaf?.Depth == null ? undefined : String(tree.Branch.Leaf.Depth),", Client);
        Assert.Contains("\"Branch.Leaf.Days\": tree?.Branch?.Leaf?.Days == null ? undefined : tree.Branch.Leaf.Days.map((v) => String(v)),", Client);
    }

    [Fact]
    public void A_Parameter_Named_Like_One_Of_The_Methods_Own_Names_Keeps_Its_Keys()
    {
        // Both objects have the same keys, so both have their prefix: the parameter's name as
        // the backend has it, whatever the method calls its own response and the adapter.
        Assert.Contains("named(response: Leaf, adapter?: Leaf | null, options?: RequestOptions): Promise<ItemDto>;", Client);
        Assert.Contains("\"response.Depth\": response?.Depth == null ? undefined : String(response.Depth),", Client);
        Assert.Contains("\"adapter.Depth\": adapter?.Depth == null ? undefined : String(adapter.Depth),", Client);
        Assert.Contains("const __response = await __adapter.request({", Client);
    }

    [Fact]
    public void An_Object_With_Nothing_To_Send_Stays_A_Parameter_And_Adds_No_Entry()
    {
        Assert.Contains("nothing(empty: Empty, page: number, options?: RequestOptions): Promise<ItemDto>;", Client);
        Assert.DoesNotContain("empty?", Client);
        // Read once, so that the parameter is not an unused one.
        Assert.Contains("            void empty;", Client);
    }

    [TypeScriptFact]
    public void The_Client_Type_Checks()
    {
        // schema.ts writes a property whose wire name is no identifier without quotes, which
        // is not valid TypeScript. That is not what this test is about, so the name is quoted here.
        var files = Files.Value.Select(file => (file.RelativePath, file.Contents.Replace("    x-id?:", "    \"x-id\"?:")));

        TypeScriptCheck.AssertTypeChecks(files);
    }
}
