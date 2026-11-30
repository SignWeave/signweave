using SignWeave.Generators.TypeScript.Tests.Fixtures;
using SignWeave.Roslyn.Extraction;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Emitters;

/// <summary>
/// #195, ADR 0020: the catch-all arm keeps the response's text in <c>body</c> and, when the
/// response says it is JSON and the text parses, has the parsed value in <c>json</c>. A caller
/// no longer has to guess whether parsing the text is worth trying.
/// </summary>
public sealed class CatchAllArmTests
{
    private static readonly Lazy<IReadOnlyList<EmittedFile>> Files = new(Generate);

    private static IReadOnlyList<EmittedFile> Generate()
    {
        var compilation = SourceCompilation.Build("""
            using Microsoft.AspNetCore.Http.HttpResults;
            using Microsoft.AspNetCore.Mvc;

            namespace MyApp;

            public sealed record ItemDto(int Id);

            [ApiController, Route("items")]
            public sealed class ItemsController : ControllerBase
            {
                [HttpGet("{id}")] public Results<Ok<ItemDto>, NotFound> Get(string id) => default!;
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

    // Answers every call with status 500 and the content type and text given on the command
    // line of the test, and prints the arm the client returns.
    private const string Script = """
        import { createItemsClient } from "./rest-client";
        import type { HttpAdapter, HttpResponse } from "./runtime/http-adapter";

        const answers: [string | null, string][] = __ANSWERS__;

        async function main() {
            for (const [contentType, text] of answers) {
                const adapter: HttpAdapter = {
                    async request() {
                        return { status: 500, headers: { get: (name) => (name.toLowerCase() === "content-type" ? contentType : null) }, text: async () => text, blob: async () => new Blob(), clone(this: HttpResponse): HttpResponse { return this; } };
                    },
                };
                const r = await createItemsClient(adapter).get("1");
                if (!r.unexpected) throw new Error("expected the catch-all arm");
                // The arm narrows to its members without a cast.
                const body: string = r.body;
                const json: unknown = r.json;
                console.log(JSON.stringify({ status: r.status, body, hasJson: "json" in r, json: json === undefined ? null : json }));
            }
        }
        main();
        """;

    private static IReadOnlyList<string> Run(params (string? ContentType, string Text)[] answers)
    {
        var literal = System.Text.Json.JsonSerializer.Serialize(answers.Select(a => new[] { a.ContentType, a.Text }));
        var output = TypeScriptCheck.Run(
            [.. Files.Value.Select(f => (f.RelativePath, f.Contents)), ("main.ts", Script.Replace("__ANSWERS__", literal, StringComparison.Ordinal))], "main.ts");
        return output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    [TypeScriptFact]
    public void A_Json_Response_Is_Parsed_And_Its_Text_Is_Kept()
    {
        var lines = Run(
            ("application/json", """{"code":"boom"}"""),
            ("application/problem+json; charset=utf-8", """{"title":"Boom"}"""),
            ("application/json", "null"));

        Assert.Equal("""{"status":500,"body":"{\"code\":\"boom\"}","hasJson":true,"json":{"code":"boom"}}""", lines[0]);
        Assert.Equal("""{"status":500,"body":"{\"title\":\"Boom\"}","hasJson":true,"json":{"title":"Boom"}}""", lines[1]);
        // JSON null is a value: the member is there.
        Assert.Equal("""{"status":500,"body":"null","hasJson":true,"json":null}""", lines[2]);
    }

    [TypeScriptFact]
    public void Anything_Else_Has_Its_Text_And_No_Json_Member()
    {
        var lines = Run(
            ("text/html", "<html>Bad Gateway</html>"),
            ("text/plain", """{"looks":"like json"}"""),
            // Nothing says it is JSON, so it is not tried: text that happens to parse ("502") is not a value.
            (null, "502"),
            ("application/json", "<html>"),
            ("application/json", ""));

        Assert.Equal("""{"status":500,"body":"<html>Bad Gateway</html>","hasJson":false,"json":null}""", lines[0]);
        Assert.Equal("""{"status":500,"body":"{\"looks\":\"like json\"}","hasJson":false,"json":null}""", lines[1]);
        Assert.Equal("""{"status":500,"body":"502","hasJson":false,"json":null}""", lines[2]);
        Assert.Equal("""{"status":500,"body":"<html>","hasJson":false,"json":null}""", lines[3]);
        Assert.Equal("""{"status":500,"body":"","hasJson":false,"json":null}""", lines[4]);
    }

    [Fact]
    public void The_Arm_Is_Typed_With_An_Optional_Json_Member_And_Read_By_The_Runtime()
    {
        var client = Files.Value.Single(f => f.RelativePath == "rest-client.ts").Contents;
        var runtime = Files.Value.Single(f => f.RelativePath == "runtime/http-adapter.ts").Contents;

        Assert.Contains("| { status: number; body: string; json?: unknown; unexpected: true }", client);
        Assert.Contains("default: return readUnexpected(response);", client);
        Assert.Contains("readUnexpected", client.Split('\n').Single(l => l.StartsWith("import {", StringComparison.Ordinal) && l.Contains("./runtime/http-adapter", StringComparison.Ordinal)));
        Assert.Contains("export async function readUnexpected(response: HttpResponse): Promise<{ status: number; body: string; json?: unknown; unexpected: true }> {", runtime);
    }
}
