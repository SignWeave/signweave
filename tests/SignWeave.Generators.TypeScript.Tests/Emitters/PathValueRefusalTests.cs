using SignWeave.Generators.TypeScript.Tests.Fixtures;
using SignWeave.Roslyn.Extraction;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Emitters;

/// <summary>
/// #160, ADR 0030: a path value that can never be a route value is refused before the request.
/// A value of exactly "." or ".." is resolved as a path by the URL parser, so <c>get("..")</c>
/// would request the parent route; an empty value requests the collection route.
/// </summary>
public sealed class PathValueRefusalTests
{
    private static readonly Lazy<IReadOnlyList<EmittedFile>> Files = new(Generate);

    private static IReadOnlyList<EmittedFile> Generate()
    {
        var compilation = SourceCompilation.Build("""
            using System;
            using Microsoft.AspNetCore.Mvc;

            namespace MyApp;

            public sealed record ItemDto(int Id);

            [ApiController, Route("things")]
            public sealed class ThingsController : ControllerBase
            {
                [HttpGet("{id}")] public ActionResult<ItemDto> Get(string id) => default!;
                [HttpGet("n/{id}")] public ActionResult<ItemDto> Nullable(string? id) => default!;
                [HttpGet("num/{n}")] public ActionResult<ItemDto> Number(int n) => default!;
                [HttpGet("files/{*path}")] public ActionResult<ItemDto> File(string path) => default!;
                [HttpGet("blobs/{**rest}")] public ActionResult<ItemDto> Blob(string? rest = null) => default!;
                [HttpGet("opt/{id?}")] public ActionResult<ItemDto> Optional(string? id = null) => default!;
                [HttpGet("page/{page:int?}")] public ActionResult<ItemDto> Page(int? page = null) => default!;
                [HttpGet("gopt/{id:guid?}")] public ActionResult<ItemDto> OptionalGuid(Guid? id = null) => default!;

                // A placeholder that is only part of its segment.
                [HttpGet("v{version}/info")] public ActionResult<ItemDto> Info(string version) => default!;
                [HttpGet("dl/{name}.{ext}")] public ActionResult<ItemDto> Download(string name, string ext) => default!;
                [HttpGet("hidden/.{name}")] public ActionResult<ItemDto> Hidden(string name) => default!;

                // A segment the caller may pass no value for, but which is not the end of the path.
                [HttpGet("mid/{x?}/tail")] public ActionResult<ItemDto> Mid(string? x = null) => default!;
                [HttpGet("def/{x=1}/tail")] public ActionResult<ItemDto> Default(string? x = null) => default!;
                [HttpGet("two/{a?}/{b:int?}")] public ActionResult<ItemDto> Two(string? a = null, int? b = null) => default!;
            }

            [ApiController]
            public sealed class RootController : ControllerBase
            {
                [HttpGet("{**rest}")] public ActionResult<ItemDto> Any(string rest) => default!;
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

    // Calls the generated client with an adapter that records the path, and prints one line
    // per call: the requested path, or the error and that nothing was sent.
    private const string Script = """
        import { createRootClient, createThingsClient } from "./rest-client";
        import type { HttpAdapter, HttpResponse } from "./runtime/http-adapter";

        let requested: string | undefined;
        const adapter: HttpAdapter = {
            async request(input) {
                requested = input.path;
                return { status: 200, headers: { get: () => "application/json" }, text: async () => "{\"id\":1}", blob: async () => new Blob(), clone(this: HttpResponse): HttpResponse { return this; } };
            },
        };
        const things = createThingsClient(adapter);
        const root = createRootClient(adapter);

        async function attempt(label: string, call: () => Promise<unknown>): Promise<void> {
            requested = undefined;
            try {
                await call();
                console.log(`${label} => ${requested}`);
            } catch (error) {
                const kind = error instanceof RangeError ? "RangeError" : "another error";
                console.log(`${label} => ${kind}: ${(error as Error).message} Sent: ${requested ?? "nothing"}.`);
            }
        }

        async function main(): Promise<void> {
            await attempt("get .", () => things.get("."));
            await attempt("get ..", () => things.get(".."));
            await attempt("get empty", () => things.get(""));
            await attempt("get ...", () => things.get("..."));
            await attempt("get %2e%2e", () => things.get("%2e%2e"));
            await attempt("get ../x", () => things.get("../x"));
            await attempt("nullable null", () => things.nullable(null));
            await attempt("number 5", () => things.number(5));
            await attempt("file a/../b", () => things.file("a/../b"));
            await attempt("file ./a", () => things.file("./a"));
            await attempt("file a/b c.txt", () => things.file("a/b c.txt"));
            await attempt("file empty", () => things.file(""));
            await attempt("blob none", () => things.blob());
            await attempt("blob a/./b", () => things.blob("a/./b"));
            await attempt("optional none", () => things.optional());
            await attempt("optional null", () => things.optional(null));
            await attempt("optional empty", () => things.optional(""));
            await attempt("optional ..", () => things.optional(".."));
            await attempt("optional x", () => things.optional("x"));
            await attempt("page none", () => things.page());
            await attempt("page 3", () => things.page(3));
            await attempt("guid empty", () => things.optionalGuid(""));
            await attempt("info ..", () => things.info(".."));
            await attempt("info empty", () => things.info(""));
            await attempt("download .. txt", () => things.download("..", "txt"));
            await attempt("download a .", () => things.download("a", "."));
            await attempt("download a empty", () => things.download("a", ""));
            await attempt("hidden profile", () => things.hidden("profile"));
            await attempt("hidden .", () => things.hidden("."));
            await attempt("mid a", () => things.mid("a"));
            await attempt("mid none", () => things.mid(null));
            await attempt("mid empty", () => things.mid(""));
            await attempt("default 2", () => things.default("2"));
            await attempt("default none", () => things.default(null));
            await attempt("two none", () => things.two());
            await attempt("two a", () => things.two("a"));
            await attempt("two a 7", () => things.two("a", 7));
            await attempt("two none 7", () => things.two(undefined, 7));
            await attempt("two empty 7", () => things.two("", 7));
            await attempt("root a/b", () => root.any("a/b"));
            await attempt("root empty", () => root.any(""));
            await attempt("root /x", () => root.any("/x"));
            await attempt("root //evil.example/x", () => root.any("//evil.example/x"));
            await attempt("file /a/b", () => things.file("/a/b"));
        }

        void main();
        """;

    [TypeScriptFact]
    public void A_Path_Value_That_Can_Never_Be_A_Route_Value_Is_Refused_Before_The_Request()
    {
        var output = TypeScriptCheck.Run([.. Files.Value.Select(file => (file.RelativePath, file.Contents)), ("main.ts", Script)], "main.ts");

        Assert.Equal(
            """
            get . => RangeError: The path value 'id' must not be ".". Sent: nothing.
            get .. => RangeError: The path value 'id' must not be "..". Sent: nothing.
            get empty => RangeError: The path value 'id' must not be empty. Sent: nothing.
            get ... => /things/...
            get %2e%2e => /things/%252e%252e
            get ../x => /things/..%2Fx
            nullable null => RangeError: The path value 'id' must not be empty. Sent: nothing.
            number 5 => /things/num/5
            file a/../b => RangeError: The path value 'path' must not contain the segment "..". Sent: nothing.
            file ./a => RangeError: The path value 'path' must not contain the segment ".". Sent: nothing.
            file a/b c.txt => /things/files/a/b%20c.txt
            file empty => /things/files/
            blob none => /things/blobs
            blob a/./b => RangeError: The path value 'rest' must not contain the segment ".". Sent: nothing.
            optional none => /things/opt
            optional null => /things/opt
            optional empty => /things/opt
            optional .. => RangeError: The path value 'id' must not be "..". Sent: nothing.
            optional x => /things/opt/x
            page none => /things/page
            page 3 => /things/page/3
            guid empty => /things/gopt
            info .. => /things/v../info
            info empty => RangeError: The path value 'version' must not be empty. Sent: nothing.
            download .. txt => /things/dl/...txt
            download a . => /things/dl/a..
            download a empty => RangeError: The path value 'ext' must not be empty. Sent: nothing.
            hidden profile => /things/hidden/.profile
            hidden . => RangeError: The path value 'name' must not be ".". Sent: nothing.
            mid a => /things/mid/a/tail
            mid none => RangeError: The path value 'x' must not be empty. Sent: nothing.
            mid empty => RangeError: The path value 'x' must not be empty. Sent: nothing.
            default 2 => /things/def/2/tail
            default none => RangeError: The path value 'x' must not be empty. Sent: nothing.
            two none => /things/two
            two a => /things/two/a
            two a 7 => /things/two/a/7
            two none 7 => RangeError: The path value 'a' must not be empty. Sent: nothing.
            two empty 7 => RangeError: The path value 'a' must not be empty. Sent: nothing.
            root a/b => /a/b
            root empty => /
            root /x => RangeError: The path value 'rest' starts the path and must not start with "/". Sent: nothing.
            root //evil.example/x => RangeError: The path value 'rest' starts the path and must not start with "/". Sent: nothing.
            file /a/b => /things/files//a/b
            """.ReplaceLineEndings("\n"),
            output.ReplaceLineEndings("\n"));
    }

    [Fact]
    public void Every_Path_Value_Goes_Through_A_Runtime_Helper_That_Gets_The_Parameters_Name()
    {
        var client = Files.Value.First(f => f.RelativePath == "rest-client.ts").Contents;

        Assert.Contains("import { ApiError, errorText, jsonBody, hasPathValue, pathPart, pathRest, pathSegment, queryString } from \"./runtime/http-adapter\";", client);
        Assert.Contains("path: `/things/${pathSegment(\"id\", id)}`,", client);
        Assert.Contains("path: `/things/num/${pathSegment(\"n\", n)}`,", client);
        Assert.Contains("path: `/things/files/${pathRest(\"path\", path)}`,", client);
        // A segment the route matches without is left out when it has no value.
        Assert.Contains("path: `/things/blobs${hasPathValue(rest) ? \"/\" + pathRest(\"rest\", rest) : \"\"}`,", client);
        Assert.Contains("path: `/things/opt${hasPathValue(id) ? \"/\" + pathSegment(\"id\", id) : \"\"}`,", client);
        Assert.Contains("path: `/things/page${hasPathValue(page) ? \"/\" + pathSegment(\"page\", page) : \"\"}`,", client);
        // Next to other text a value cannot be a dot segment; next to a dot alone it can.
        Assert.Contains("path: `/things/v${pathPart(\"version\", version)}/info`,", client);
        Assert.Contains("path: `/things/dl/${pathPart(\"name\", name)}.${pathPart(\"ext\", ext)}`,", client);
        Assert.Contains("path: `/things/hidden/.${pathSegment(\"name\", name)}`,", client);
        // Not the end of the path: the segment is needed, whatever the placeholder says.
        Assert.Contains("path: `/things/mid/${pathSegment(\"x\", x)}/tail`,", client);
        Assert.Contains("path: `/things/def/${pathSegment(\"x\", x)}/tail`,", client);
        // Left out only together with every later segment.
        Assert.Contains("path: `/things/two${hasPathValue(a) || hasPathValue(b) ? \"/\" + pathSegment(\"a\", a) : \"\"}${hasPathValue(b) ? \"/\" + pathSegment(\"b\", b) : \"\"}`,", client);
        // A catch-all that starts the path must not start with "/".
        Assert.Contains("path: `/${pathRest(\"rest\", rest, true)}`,", client);

        // No path value is encoded in place, past the helpers.
        Assert.DoesNotContain("encodeURIComponent", client);
    }
}
