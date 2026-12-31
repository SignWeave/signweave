using SignWeave.Generators.TypeScript.Tests.Fixtures;
using SignWeave.Roslyn.Extraction;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Emitters;

/// <summary>
/// #240: what the TypeScript client writes for a <c>[FromHeader]</c> parameter.
/// <c>HeaderParameterRoundTripTests</c> takes the headers to a model binder.
/// </summary>
public sealed class HeaderParameterEmitterTests
{
    private static readonly Lazy<IReadOnlyList<EmittedFile>> Files = new(() => Generate("typescript"));

    private static IReadOnlyList<EmittedFile> Generate(string target)
    {
        var compilation = SourceCompilation.Build("""
            using System;
            using System.Text.Json.Serialization;
            using Microsoft.AspNetCore.Mvc;

            namespace MyApp;

            // A string on the wire, and one member under another name than its own.
            [JsonConverter(typeof(JsonStringEnumConverter))]
            public enum Shape { Round, [JsonStringEnumMemberName("four-sided")] Square }

            public sealed record Item(int Id);

            [ApiController, Route("items")]
            public sealed class ItemsController : ControllerBase
            {
                [HttpGet("a")] public ActionResult<Item> One([FromHeader(Name = "X-Tenant")] string tenant) => default!;
                [HttpPost("b")] public ActionResult<Item> WithBody(Item item, [FromHeader(Name = "Idempotency-Key")] string key, [FromHeader(Name = "If-Match")] string? etag = null) => default!;
                [HttpGet("c")] public ActionResult<Item> ByShape([FromHeader(Name = "X-Shape")] Shape shape, [FromHeader] Shape[]? shapes = null) => default!;
                [HttpGet("d")] public ActionResult<Item> Odd([FromHeader(Name = "a'b")] string? odd = null) => default!;
                [HttpGet("e")] public ActionResult<Item> Cookies([FromHeader] string cookie, int n) => default!;
            }
            """);
        var model = SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "MyApp",
            Target = target,
            Config = TestConfig.WithoutValidationArm(),
        }).Model;
        return TypeScriptGenerator.Generate(model, new GeneratorOptions { GeneratorVersion = "0.1.0-test", EmitBanner = false });
    }

    private static string Client => Files.Value.First(f => f.RelativePath == "rest-client.ts").Contents;

    [Fact]
    public void A_Header_Parameter_Is_An_Entry_Of_The_Requests_Headers()
    {
        Assert.Contains("one(params: ItemsOneParams, options?: RequestOptions): Promise<ApiResponse<200, Item> | UnexpectedResponse>;", Client);
        Assert.Contains("headers: { ...requestHeader(\"tenant\", \"X-Tenant\", params?.tenant == null ? undefined : String(params.tenant)) },", Client);
        Assert.Contains("import { handledArm as handledArm$, jsonBody, queryString, readUnexpected, requestHeader } from \"./runtime/http-adapter\";", Client);
    }

    [Fact]
    public void Next_To_A_Body_It_Stands_Behind_The_Content_Type()
    {
        Assert.Contains("withBody(body: Item, params: ItemsWithBodyParams, options?: RequestOptions): Promise<ApiResponse<200, Item> | UnexpectedResponse>;", Client);
        Assert.Contains(
            "headers: { \"Content-Type\": \"application/json\", ...requestHeader(\"key\", \"Idempotency-Key\", params?.key == null ? undefined : String(params.key)), "
            + "...requestHeader(\"etag\", \"If-Match\", params?.etag == null ? undefined : String(params.etag)) },",
            Client);
    }

    [Fact]
    public void An_Enum_Is_Written_By_Its_Member_Name_And_Its_Type_Is_Imported()
    {
        Assert.Contains("import type { Item, Shape } from \"./schema\";", Client);
        Assert.Contains("const __ShapeMemberNames: ReadonlyMap<unknown, string> = new Map<unknown, string>([[\"four-sided\", \"Square\"]]);", Client);
        Assert.Contains(
            "headers: { ...requestHeader(\"shape\", \"X-Shape\", params?.shape == null ? undefined : __ShapeMemberNames.get(params.shape) ?? String(params.shape)), "
            + "...requestHeader(\"shapes\", \"shapes\", params?.shapes == null ? undefined : params.shapes.map((v) => __ShapeMemberNames.get(v) ?? String(v))) },",
            Client);
    }

    [Fact]
    public void A_Header_Name_Is_Escaped_As_A_String_Literal()
        => Assert.Contains("...requestHeader(\"odd\", \"a'b\", params?.odd == null ? undefined : String(params.odd))", Client);

    [Fact]
    public void A_Header_A_Browser_Sets_Itself_Is_An_Optional_Member()
    {
        // The other member is required, so the object is.
        Assert.Contains("export interface ItemsCookiesParams {\n    cookie?: string | undefined;\n    n: number;\n}\n", Client);
        Assert.Contains("cookies(params: ItemsCookiesParams, options?: RequestOptions): Promise<ApiResponse<200, Item> | UnexpectedResponse>;", Client);
    }

    [TypeScriptFact]
    public void The_Output_Type_Checks_Under_The_Strict_Settings_And_For_ES2019()
    {
        foreach (var target in new[] { "typescript", "vue", "react" })
        {
            var files = Generate(target).Select(f => (f.RelativePath, f.Contents)).ToList();
            TypeScriptCheck.AssertTypeChecks(files);
            TypeScriptCheck.AssertTypeChecks(files, """{ "target": "ES2019" }""");
        }
    }
}
