using System.Globalization;
using System.Text;
using SignWeave.Generators.TypeScript.Tests.Fixtures;
using SignWeave.Roslyn.Extraction;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Emitters;

/// <summary>
/// #232: an arm whose body is a <c>string</c> is read by the response's content type: the text
/// as it is, unless the content type says it is JSON. A success arm with <c>stringBody</c>, an
/// error arm with <c>tryReadString</c>, which never throws. Every other arm is read as before.
/// The round trip against a backend is <c>TextResponseRoundTripTests</c>.
/// </summary>
public sealed class StringResponseTests
{
    private const string Greeting = "grüße";

    private static readonly Lazy<IReadOnlyList<EmittedFile>> Files = new(() => Generate("""
        using System;
        using Microsoft.AspNetCore.Http.HttpResults;
        using Microsoft.AspNetCore.Mvc;

        namespace MyApp;

        public sealed record ItemDto(int Id);

        [Route("names")]
        public sealed class NamesController : ControllerBase
        {
            [HttpGet("one")] public ActionResult<string> One() => "x";
            [HttpGet("typed")] public Ok<string> Typed() => default!;
            [HttpGet("arms/{id}")] public Results<Ok<string>, Created<string>, NotFound<string>> Arms(int id) => default!;
            [HttpGet("maybe")] public Results<Ok<string>, Ok, NotFound> Maybe() => default!;
            [HttpGet("maybe-one")] public Results<Ok<string>, Ok> MaybeOne() => default!;
            [HttpGet("param")] public string Param(string stringBody) => stringBody;

            // No string: parsed as JSON.
            [HttpGet("many")] public string[] Many() => [];
            [HttpGet("id")] public Guid Id() => Guid.Empty;
            [HttpGet("item")] public ItemDto Item() => new(1);
        }
        """));

    private static IReadOnlyList<EmittedFile> Generate(string source)
    {
        var model = SymbolExtractor.ExtractFromCompilation(SourceCompilation.Build(source), new ExtractionOptions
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
    public void A_String_Body_Of_A_Success_Arm_Is_Read_With_StringBody()
    {
        Assert.Contains("import { discardBody, jsonBody, pathSegment, queryString, readUnexpected, responseText, stringBody, tryReadString } from \"./runtime/http-adapter\";", Client);
        // A single response.
        Assert.Contains("one(options?: RequestOptions): Promise<ApiResponse<200, string> | UnexpectedResponse>;", Client);
        // Every success arm: of the three single responses, and of the result with several.
        Assert.Equal(4, Client.Split("case 200: return { status: 200, body: stringBody(response, await responseText(response)) };").Length - 1);
        Assert.Contains("case 201: return { status: 201, body: stringBody(response, await responseText(response)) };", Client);
        // An optional body is there when the response has text: of a single response, and of a result.
        Assert.Equal(2, Client.Split("case 200: { const __text = await responseText(response); return __text ? { status: 200, body: stringBody(response, __text) } : { status: 200 }; }").Length - 1);
    }

    [Fact]
    public void A_String_Body_Of_An_Error_Arm_Is_Read_By_Content_Type_Without_Throwing()
    {
        // ADR 0027, addendum: the text as it is, a JSON string parsed, and never an error.
        Assert.Contains("case 404: { const __body = await tryReadString(response); return __body === undefined ? { status: 404 } : { status: 404, body: __body }; }", Client);
    }

    [Fact]
    public void A_Body_That_Is_No_String_Is_Read_As_Before()
    {
        Assert.Contains("case 200: return { status: 200, body: jsonBody<string[]>(response, await response.text()) };", Client);
        Assert.Contains("case 200: return { status: 200, body: jsonBody<string>(response, await response.text()) };", Client); // the Guid
        Assert.Contains("case 200: return { status: 200, body: jsonBody<ItemDto>(response, await response.text()) };", Client);
    }

    [Fact]
    public void A_Parameter_Named_Like_A_Helper_Steps_Aside()
    {
        Assert.Contains("param(stringBody_: string, options?: RequestOptions): Promise<ApiResponse<200, string> | UnexpectedResponse>;", Client);
    }

    [Fact]
    public void A_Client_Without_A_String_Response_Does_Not_Import_The_Helpers()
    {
        var client = Generate("""
            using Microsoft.AspNetCore.Mvc;

            namespace MyApp;

            [Route("names")]
            public sealed class NamesController : ControllerBase
            {
                [HttpGet] public string[] Many() => [];
            }
            """).First(f => f.RelativePath == "rest-client.ts").Contents;

        Assert.DoesNotContain("stringBody", client);
        Assert.DoesNotContain("responseText", client);
        Assert.DoesNotContain("tryReadString", client);
    }

    [TypeScriptFact]
    public void The_Client_Type_Checks()
        => TypeScriptCheck.AssertTypeChecks(Files.Value.Select(f => (f.RelativePath, f.Contents)));

    // Answers each call with the content type and the bytes of the test, and prints what the
    // client returns. text() decodes the bytes as UTF-8, as fetch does whatever the charset is.
    private const string Script = """
        import { createNamesClient } from "./rest-client";
        import { ok, type HttpAdapter, type HttpResponse } from "./runtime/http-adapter";

        const answers: [string | null, string][] = __ANSWERS__;
        const status: number = __STATUS__;

        // As Base64, so that the console's encoding does not matter.
        const print = (value: unknown) => console.log(btoa(Array.from(new TextEncoder().encode(JSON.stringify(value)), (byte) => String.fromCharCode(byte)).join("")));

        async function main() {
            for (const [contentType, base64] of answers) {
                const bytes = Uint8Array.from(atob(base64), (char) => char.charCodeAt(0));
                const adapter: HttpAdapter = {
                    async request() {
                        return {
                            status,
                            headers: { get: (name) => (name.toLowerCase() === "content-type" ? contentType : null) },
                            text: async () => new TextDecoder().decode(bytes),
                            blob: async () => new Blob([bytes]),
                            clone(this: HttpResponse): HttpResponse { return this; },
                        };
                    },
                };
                try {
                    if (status === 200) {
                        const one: string = await ok(createNamesClient(adapter).one());
                        print(one);
                    } else {
                        print(await createNamesClient(adapter).arms(1));
                    }
                } catch (error) {
                    print({ threw: (error as Error).name });
                }
            }
        }
        main();
        """;

    private static string[] Run(int status, params (string? ContentType, byte[] Bytes)[] answers)
    {
        var literal = System.Text.Json.JsonSerializer.Serialize(answers.Select(a => new[] { a.ContentType, Convert.ToBase64String(a.Bytes) }));
        var script = Script.Replace("__ANSWERS__", literal, StringComparison.Ordinal)
            .Replace("__STATUS__", status.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        var output = TypeScriptCheck.Run([.. Files.Value.Select(f => (f.RelativePath, f.Contents)), ("main.ts", script)], "main.ts");
        return output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => Encoding.UTF8.GetString(Convert.FromBase64String(line)))
            .ToArray();
    }

    private static string[] Run(params (string? ContentType, string Text)[] answers)
        => Run(200, answers.Select(a => (a.ContentType, Encoding.UTF8.GetBytes(a.Text))).ToArray());

    private static string Json(object value) => System.Text.Json.JsonSerializer.Serialize(value, new System.Text.Json.JsonSerializerOptions
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    });

    [TypeScriptFact]
    public void The_Content_Type_Says_Whether_The_Text_Is_Json()
    {
        var lines = Run(
            ("text/plain; charset=utf-8", "plain"),
            ("text/plain; charset=utf-8", "123"),
            ("text/plain; charset=utf-8", "\"q\""),
            ("text/plain", ""),
            ("text/html", "<b>x</b>"),
            ("application/json; charset=utf-8", "\"plain\""),
            ("application/json", "\"123\""),
            ("application/json", "\"\\\"q\\\"\""),
            ("application/vnd.api+json", "\"x\""),
            // JSON it claims to be and is not: as for every success arm, that is an error.
            ("application/json", "plain"));

        Assert.Equal(
            [Json("plain"), Json("123"), Json("\"q\""), Json(""), Json("<b>x</b>"), Json("plain"), Json("123"), Json("\"q\""), Json("x"), """{"threw":"SyntaxError"}"""],
            lines);
    }

    [TypeScriptFact]
    public void Json_That_Is_No_String_Is_Refused()
    {
        // The method is typed string: an object, a number or null under that type would fail
        // somewhere else, later. The .NET client refuses them as well.
        var lines = Run(
            ("application/json", """{"a":1}"""),
            ("application/json", "123"),
            ("application/json", """["a"]"""),
            ("application/json", "null"));

        Assert.Equal(4, lines.Length);
        Assert.All(lines, line => Assert.Equal("""{"threw":"TypeError"}""", line));
    }

    [TypeScriptFact]
    public void Without_A_Content_Type_The_Text_Is_Taken_As_It_Is()
    {
        // An adapter that returns no headers. Nothing says that the text is JSON, and text
        // that is a JSON string as well would lose its quotes.
        var lines = Run(
            (null, "\"quoted\""),
            (null, "plain"),
            (null, "123"),
            (null, "\"open"),
            (null, ""));

        Assert.Equal([Json("\"quoted\""), Json("plain"), Json("123"), Json("\"open"), Json("")], lines);
    }

    [TypeScriptFact]
    public void Text_In_Another_Charset_Is_Decoded_With_It()
    {
        var lines = Run(
            200,
            ("text/plain; charset=iso-8859-1", Encoding.Latin1.GetBytes(Greeting)),
            ("text/plain; charset=\"ISO-8859-1\"", Encoding.Latin1.GetBytes(Greeting)),
            ("text/plain;format=flowed; Charset=utf-16le", Encoding.Unicode.GetBytes(Greeting)),
            ("text/plain; charset=utf-8", Encoding.UTF8.GetBytes(Greeting)),
            ("text/plain", Encoding.UTF8.GetBytes(Greeting)),
            // A charset the platform does not know: the text as text() has it.
            ("text/plain; charset=x-no-such-charset", Encoding.UTF8.GetBytes(Greeting)));

        Assert.Equal(6, lines.Length);
        Assert.All(lines, line => Assert.Equal(Json(Greeting), line));
    }

    [TypeScriptFact]
    public void An_Error_Arm_Has_Its_String_As_Text_Or_From_Json_And_Never_Throws()
    {
        var lines = Run(
            404,
            ("text/plain; charset=utf-8", Encoding.UTF8.GetBytes("reason")),
            ("application/json; charset=utf-8", Encoding.UTF8.GetBytes("\"reason\"")),
            ("text/plain; charset=iso-8859-1", Encoding.Latin1.GetBytes(Greeting)),
            (null, Encoding.UTF8.GetBytes("\"quoted\"")),
            // No body, JSON that is no string, and JSON that is none: the status alone.
            ("text/plain", []),
            ("application/problem+json", Encoding.UTF8.GetBytes("""{"title":"Not Found"}""")),
            ("application/json", Encoding.UTF8.GetBytes("<html>")));

        Assert.Equal(
            [
                Json(new { status = 404, body = "reason" }),
                Json(new { status = 404, body = "reason" }),
                Json(new { status = 404, body = Greeting }),
                Json(new { status = 404, body = "\"quoted\"" }),
                """{"status":404}""",
                """{"status":404}""",
                """{"status":404}""",
            ],
            lines);
    }
}
