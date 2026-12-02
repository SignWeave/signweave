using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #262: a member of a value type that model binding leaves at its default is optional in a
/// type that is only a query object or a form, and takes an explicit <c>undefined</c> under
/// <c>exactOptionalPropertyTypes</c>, which the client leaves out like a missing key. What the
/// framework does is pinned by <c>MissingMemberBindingTests</c> in the .NET generator's tests.
/// </summary>
public sealed class MissingMemberRoundTripTests
{
    private const string Backend = """
        using System.ComponentModel.DataAnnotations;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.AspNetCore.Mvc.ModelBinding;

        namespace Backend;

        public enum Order { Asc, Desc }

        public class Search
        {
            public bool Descending { get; init; }
            public int Page { get; set; }
            public Order By { get; set; }
            [Required] public int Size { get; set; }
            [BindRequired] public int Must { get; set; }
        }

        public class Sheet
        {
            public int Copies { get; set; }
            public bool Color { get; set; }
        }

        public class Shelf { public int Count { get; set; } }

        public class Window { public int Width { get; set; } }

        [ApiController, Route("api/m")]
        public class MissingController : ControllerBase
        {
            [HttpGet("search")] public string[] Find([FromQuery] Search search) => [$"{search.Descending} {search.Page} {search.By} {search.Size} {search.Must}"];
            [HttpPost("sheet")] public string[] Print([FromForm] Sheet sheet) => [$"{sheet.Copies} {sheet.Color}"];
            [HttpGet("shelf")] public string[] Count([FromQuery] Shelf shelf) => [$"{shelf.Count}"];
            [HttpPut("shelf")] public string[] Store(Shelf shelf) => [$"{shelf.Count}"];
            [HttpGet("window")] public Window Size([FromQuery] Window window) => window;
        }
        """;

    private static readonly Lazy<IReadOnlyList<EmittedFile>> Files = new(() => RecordedRequests.Generate(InlineBackend.Compile(Backend)));

    private static string File(string path) => Files.Value.First(f => f.RelativePath == path).Contents;

    [Fact]
    public void A_Value_Binding_Leaves_At_Its_Default_Is_Optional_And_Takes_Undefined()
    {
        var schema = File("schema.ts");

        Assert.Contains(
            "export interface Search {\n    Descending?: boolean | undefined;\n    Page?: number | undefined;\n    By?: Order | undefined;\n    Size?: number | undefined;\n    Must: number;\n}",
            schema);
        // A type that is a JSON body as well stays as the serializer reads it: required.
        Assert.Contains("export interface Shelf {\n    Count: number;\n}", schema);
        Assert.Contains("print(form: { copies?: number | undefined; color?: boolean | undefined }, options?: RequestOptions)", File("rest-client.ts"));
        // A query object that is a response as well has two shapes: optional where it is sent,
        // required where the server writes it.
        Assert.Contains("export interface Window {\n    Width: number;\n}", schema);
        Assert.Contains("export interface WindowInput {\n    Width?: number | undefined;\n}", schema);
        Assert.Contains("size(window: WindowInput, options?: RequestOptions): Promise<ApiResponse<200, Window> | UnexpectedResponse>;", File("rest-client.ts"));
    }

    private const string Script = """
        import { createMissingClient } from "./rest-client";
        import { adapter } from "./recorder";

        async function main(): Promise<void> {
            const missing = createMissingClient(adapter);
            await missing.find({ Must: 1 });
            await missing.find({ Must: 1, Descending: undefined, Page: undefined, By: undefined, Size: undefined });
            await missing.find({ Must: 1, Descending: true, Page: 2, Size: 3 });
            // The replay below sends a form as .NET's multipart content, which ASP.NET Core refuses
            // without a part; the empty form goes through fetch in the test above.
            await missing.print({ color: true });
            await missing.print({ copies: undefined, color: true });
            await missing.count({ Count: 3 });
            // @ts-expect-error [BindRequired] has to be given.
            void (() => missing.find({}));
            // @ts-expect-error A type that is a JSON body as well is strict everywhere.
            void (() => missing.count({}));
        }

        void main();
        """;

    [TypeScriptFact]
    public async Task A_Form_Without_Any_Field_Is_Read_By_The_Server()
    {
        // fetch sends an empty FormData as a multipart body with its closing boundary only, which
        // ASP.NET Core reads (Node's fetch; browsers were not tested). The request goes over the
        // network to the hosted backend, as fetch builds it.
        await using var backend = await InlineBackend.HostAsync(Backend, listen: true);
        var script = """
            import { createMissingClient } from "./rest-client";
            import { createHttpAdapter } from "./runtime/http-client";
            import { ok } from "./runtime/http-adapter";

            async function main(): Promise<void> {
                const missing = createMissingClient(createHttpAdapter({ baseUrl: "__BASE__" }));
                console.log(JSON.stringify(await ok(missing.print({}))));
                console.log(JSON.stringify(await ok(missing.print({ copies: undefined }))));
            }

            void main();
            """.Replace("__BASE__", backend.BaseUrl, StringComparison.Ordinal);

        var output = TypeScriptCheck.Run([.. Files.Value.Select(f => (f.RelativePath, f.Contents)), ("main.ts", script)], "main.ts");

        Assert.Equal(["[\"0 False\"]", "[\"0 False\"]"], output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }

    [TypeScriptFact]
    public async Task A_Missing_Or_Undefined_Value_Is_Left_Out_And_The_Server_Has_Its_Default()
    {
        var requests = RecordedRequests.Record(Files.Value, Script);
        await using var backend = await InlineBackend.HostAsync(Backend);

        var answers = new List<string>();
        foreach (var request in requests)
        {
            if (request.Form.Count > 0 || request is { Method: "POST", Body: null })
            {
                using var form = new MultipartFormDataContent();
                foreach (var (key, value) in request.Form)
                    form.Add(new StringContent(value), key);
                using var response = await backend.Http.PostAsync(request.Url, form);
                answers.Add($"{request.Method} {request.Url} {string.Join("&", request.Form.Select(f => f.Key + "=" + f.Value))} → {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
                continue;
            }

            answers.Add($"{request.Method} {request.Url} → {await backend.SendAsync(request.Method, request.Url, request.Body, request.Headers)}");
        }

        Assert.Equal(
            [
                "GET /api/m/search?Must=1 → 200 [\"False 0 Asc 0 1\"]",
                "GET /api/m/search?Must=1 → 200 [\"False 0 Asc 0 1\"]",
                "GET /api/m/search?Descending=true&Page=2&Size=3&Must=1 → 200 [\"True 2 Asc 3 1\"]",
                "POST /api/m/sheet color=true → 200 [\"0 True\"]",
                "POST /api/m/sheet color=true → 200 [\"0 True\"]",
                "GET /api/m/shelf?Count=3 → 200 [\"3\"]",
            ],
            answers);
    }
}
