using SignWeave.Generators.TypeScript.Tests.Fixtures;
using SignWeave.Roslyn.Extraction;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Emitters;

/// <summary>
/// #210: a wire name that is no TypeScript identifier (<c>x-id</c>, a name a kebab-case naming
/// policy produces, a name that starts with a digit) is a quoted key wherever it is declared,
/// and is read in brackets.
/// </summary>
public sealed class NonIdentifierPropertyTests
{
    private const string Types = """
        using System;
        using System.Collections.Generic;
        using System.Text.Json;
        using System.Text.Json.Serialization;
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.Extensions.DependencyInjection;

        namespace MyApp;

        public sealed record Item(
            [property: JsonPropertyName("x-id")] string Id,
            [property: JsonPropertyName("1st")] int First,
            [property: JsonPropertyName("a b")] string? Spaced,
            [property: JsonPropertyName("a.b")] string? Dotted,
            [property: JsonPropertyName("say \"hi\"")] string? Quoted,
            string PlainName);

        [JsonPolymorphic(TypeDiscriminatorPropertyName = "@kind")]
        [JsonDerivedType(typeof(Circle), "round \"one\"")]
        [JsonDerivedType(typeof(Square), "square")]
        public abstract record Figure(string Label);
        public sealed record Circle(string Label, double Radius) : Figure(Label);
        public sealed record Square(string Label, double Side) : Figure(Label);

        public sealed class Paging { [JsonPropertyName("page-no")] public int? PageNo { get; set; } }
        public sealed class Filter
        {
            [JsonPropertyName("search-text")] public string? Text { get; set; }
            [JsonPropertyName("the-paging")] public Paging? Paging { get; set; }
        }

        public sealed class Upload
        {
            [FromForm(Name = "file-name")] public string? FileName { get; set; }
            public IFormFile? File { get; set; }
        }

        [ApiController, Route("items")]
        public sealed class ItemsController : ControllerBase
        {
            [HttpGet] public ActionResult<Item> Get() => default!;
            [HttpPost] public ActionResult<Item> Create(Item item) => default!;
            [HttpPost("figure")] public ActionResult<Figure> Draw(Figure figure) => default!;
            [HttpGet("find")] public ActionResult<Item> Find([FromQuery] Filter filter) => default!;
            [HttpPost("upload")] public ActionResult<Item> Upload([FromForm] Upload upload) => default!;
        }
        """;

    private const string KebabStartup = """

        public static class Startup
        {
            public static void Configure(IServiceCollection services)
                => services.AddControllers().AddJsonOptions(o => o.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.KebabCaseLower);
        }
        """;

    private const string DefaultStartup = """

        public static class Startup
        {
            public static void Configure(IServiceCollection services) => services.AddControllers();
        }
        """;

    private static readonly Lazy<IReadOnlyList<EmittedFile>> Files = new(() => Generate(Types + DefaultStartup));

    private static readonly Lazy<IReadOnlyList<EmittedFile>> KebabFiles = new(() => Generate(Types + KebabStartup));

    private static IReadOnlyList<EmittedFile> Generate(string source)
    {
        var model = SymbolExtractor.ExtractFromCompilation(SourceCompilation.Build(source), new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "MyApp",
            Target = "typescript",
            // Not what these tests are about: the operations keep the result their action declares.
            Config = SignWeave.Tests.Shared.TestConfig.WithoutValidationArm(),
        }).Model;
        return TypeScriptGenerator.Generate(model, new GeneratorOptions { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", EmitBanner = false });
    }

    private static string Schema => Files.Value.First(f => f.RelativePath == "schema.ts").Contents;

    private static string Client => Files.Value.First(f => f.RelativePath == "rest-client.ts").Contents;

    [Fact]
    public void A_Name_That_Is_No_Identifier_Is_A_Quoted_Key()
    {
        Assert.Contains("    \"x-id\": string;", Schema);
        Assert.Contains("    \"1st\": number;", Schema);
        Assert.Contains("    \"a b\": string | null;", Schema);
        Assert.Contains("    \"a.b\": string | null;", Schema);
        Assert.Contains("    \"say \\\"hi\\\"\": string | null;", Schema);
    }

    [Fact]
    public void A_Name_That_Is_An_Identifier_Stays_Unquoted()
        => Assert.Contains("    plainName: string;", Schema);

    [Fact]
    public void An_Optional_Member_Has_Its_Mark_Behind_The_Quoted_Key()
        => Assert.Contains("    \"search-text\"?: string | null | undefined;", Schema);

    [Fact]
    public void A_Discriminator_That_Is_No_Identifier_Is_A_Quoted_Key_And_Its_Value_Is_Escaped()
    {
        Assert.Contains("({ \"@kind\": \"round \\\"one\\\"\" } & Circle)", Schema);
        Assert.Contains("({ \"@kind\": \"square\" } & Square)", Schema);
    }

    [Fact]
    public void A_Query_Member_Is_Read_In_Brackets_Through_Every_Link()
    {
        Assert.Contains("Text: filter?.[\"search-text\"] == null ? undefined : String(filter[\"search-text\"]),", Client);
        Assert.Contains(
            "\"Paging.PageNo\": filter?.[\"the-paging\"]?.[\"page-no\"] == null ? undefined : String(filter[\"the-paging\"][\"page-no\"]),", Client);
    }

    [Fact]
    public void A_Form_Field_Is_Declared_And_Read_Under_Its_Quoted_Key()
    {
        Assert.Contains("upload(form: { \"file-name\"?: string | null | undefined; ", Client);
        Assert.Contains("if (form[\"file-name\"] != null) __form.append(\"file-name\", String(form[\"file-name\"]));", Client);
    }

    [Fact]
    public void A_Kebab_Case_Policy_Quotes_Every_Name_It_Hyphenates()
    {
        var schema = KebabFiles.Value.First(f => f.RelativePath == "schema.ts").Contents;

        Assert.Contains("    \"plain-name\": string;", schema);
        Assert.Contains("    radius: number;", schema);
        // An explicit name wins over the policy, as before.
        Assert.Contains("    \"x-id\": string;", schema);
    }

    private const string Consumer = """
        import type { Figure, Item } from "./schema";
        import { createItemsClient } from "./rest-client";
        import { ok, type HttpAdapter } from "./runtime/http-adapter";

        export function read(item: Item): string {
            return item["x-id"] + String(item["1st"]) + (item["a b"] ?? "") + (item["a.b"] ?? "") + (item["say \"hi\""] ?? "") + item__PLAIN__;
        }

        export function kind(figure: Figure): string {
            return figure["@kind"] === "square" ? String(figure.side) : String(figure.radius);
        }

        export async function send(adapter: HttpAdapter): Promise<Item> {
            const client = createItemsClient(adapter);
            await client.find({ "search-text": "a", "the-paging": { "page-no": 2 } });
            await client.upload({ "file-name": "a.txt" });
            return ok(client.create({ "x-id": "a", "1st": 1, "a b": null, "a.b": null, "say \"hi\"": null, __PLAIN_KEY__: "p" }));
        }
        """;

    private static string ConsumerWith(string access, string key)
        => Consumer.Replace("__PLAIN__", access, StringComparison.Ordinal).Replace("__PLAIN_KEY__", key, StringComparison.Ordinal);

    [TypeScriptFact]
    public void The_Output_Type_Checks_And_A_Caller_Reads_And_Writes_Such_Members()
        => TypeScriptCheck.AssertTypeChecks(
            [.. Files.Value.Select(f => (f.RelativePath, f.Contents)), ("consumer.ts", ConsumerWith(".plainName", "plainName"))]);

    [TypeScriptFact]
    public void The_Output_Of_A_Kebab_Case_Backend_Type_Checks()
        => TypeScriptCheck.AssertTypeChecks(
            [.. KebabFiles.Value.Select(f => (f.RelativePath, f.Contents)), ("consumer.ts", ConsumerWith("[\"plain-name\"]", "\"plain-name\""))]);
}
