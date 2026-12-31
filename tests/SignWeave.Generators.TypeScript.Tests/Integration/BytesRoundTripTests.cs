using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.TestHost;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #171: in the TypeScript family a <c>byte[]</c> is the Base64 text System.Text.Json writes and
/// model binding reads. What the generated client sends for one, in a JSON body, a path, a query,
/// a query object and a form, arrives at a real action as the bytes; what the server writes is
/// read as that text. The backend is <c>BytesEcho.PacketsController</c>;
/// <c>BytesRoundTripTests</c> of the .NET generator's tests makes the same calls.
/// </summary>
public sealed class BytesRoundTripTests
{
    private static readonly Lazy<IReadOnlyList<EmittedFile>> Files = new(() => RecordedRequests.Generate("BytesEcho.cs"));

    private static string Schema => Files.Value.First(f => f.RelativePath == "schema.ts").Contents.Replace("\r\n", "\n", StringComparison.Ordinal);

    private static string Client => Files.Value.First(f => f.RelativePath == "rest-client.ts").Contents;

    [Fact]
    public void A_Byte_Array_And_A_Memory_Type_Are_A_String_That_Is_Documented_As_Base64()
    {
        Assert.Contains("    /** Bytes as Base64 text. */\n    data: string;\n", Schema);
        Assert.Contains("    /** Bytes as Base64 text. */\n    maybe: string | null;\n", Schema);
        Assert.Contains("    /** Bytes as Base64 text. */\n    frozen: string;\n", Schema);
        Assert.Contains("    /** Bytes as Base64 text. */\n    buffer: string;\n", Schema);
        // The member's own summary comes first.
        Assert.Contains("    /** Chunks of a file. Each string is bytes as Base64 text. */\n    chunks: string[];\n", Schema);
    }

    [Fact]
    public void Every_Other_Collection_Of_Bytes_Stays_An_Array_Of_Numbers()
    {
        Assert.Contains("    listed: number[];\n", Schema);
        Assert.Contains("    sparse: (number | null)[];\n", Schema);
    }

    [Fact]
    public void Bytes_Are_A_String_In_Every_Signature()
    {
        Assert.Contains("raw(body: string, options?: RequestOptions): Promise<ApiResponse<200, string> | UnexpectedResponse>;", Client);
        Assert.Contains("byPath(p: string, options?: RequestOptions): Promise<ApiResponse<200, string[]> | UnexpectedResponse>;", Client);
        Assert.Contains("byQuery(params: PacketsByQueryParams, options?: RequestOptions): Promise<ApiResponse<200, string[]> | UnexpectedResponse>;", Client);
        Assert.Contains("byForm(form: { hash: string; name?: string | null | undefined }, options?: RequestOptions): Promise<ApiResponse<200, string[]> | UnexpectedResponse>;", Client);
        Assert.Contains("byUpload(form: { hash?: string | null | undefined; name?: string | null | undefined }, options?: RequestOptions): Promise<ApiResponse<200, string[]> | UnexpectedResponse>;", Client);
    }

    [Fact]
    public void No_Conversion_Is_Generated()
        => Assert.DoesNotContain("btoa", string.Concat(Files.Value.Select(f => f.Contents)));

    private const string UrlScript = """
        import { createPacketsClient } from "./rest-client";
        import { adapter } from "./recorder";

        const packets = createPacketsClient(adapter);

        async function main(): Promise<void> {
            // The Base64 text of a path value has no "/" here: ASP.NET Core does not decode %2F (ADR 0028).
            await packets.byPath("AQID");
            await packets.byQuery({ q: "+//+AA==" });
            await packets.byQuery({ q: "AQID", n: "+//+AA==" });
            await packets.byQuery({ q: "AQID", n: null });
            await packets.bySearch({ hash: "+//+AA==", name: "a" });
            await packets.bySearch({});
            await packets.byForm({ hash: "+//+AA==", name: "a" });
            await packets.byUpload({ hash: "AQID" });
        }

        void main();
        """;

    [TypeScriptFact]
    public async Task Bytes_In_A_Path_A_Query_A_Query_Object_And_A_Form_Arrive()
    {
        var requests = RecordedRequests.Record(Files.Value, UrlScript);
        await using var app = await RecordedRequests.HostAsync(BytesEcho.Startup.Configure);
        var http = app.GetTestClient();

        var echoed = new List<string[]>();
        foreach (var request in requests)
            echoed.Add(await request.SendAsync(http));

        Assert.Equal(
            [
                "GET /packets/path/AQID",
                "GET /packets/query?q=%2B%2F%2F%2BAA%3D%3D",
                "GET /packets/query?q=AQID&n=%2B%2F%2F%2BAA%3D%3D",
                "GET /packets/query?q=AQID",
                "GET /packets/search?Hash=%2B%2F%2F%2BAA%3D%3D&Name=a",
                "GET /packets/search",
                "POST /packets/form",
                "POST /packets/upload",
            ],
            requests.Select(r => r.Method + " " + r.Url));
        Assert.Equal(
            [
                ["010203"],
                ["FBFFFE00", "none"],
                ["010203", "FBFFFE00"],
                ["010203", "none"],
                ["FBFFFE00", "a"],
                ["none", "none"],
                ["FBFFFE00", "a"],
                ["010203", "none"],
            ],
            echoed);
    }

    private const string EmptyScript = """
        import { createPacketsClient } from "./rest-client";
        import { adapter } from "./recorder";

        const packets = createPacketsClient(adapter);

        async function main(): Promise<void> {
            await packets.byQuery({ q: "" });
            await packets.byQuery({ q: "AQ==", n: "" });
            await packets.bySearch({ hash: "", name: "a" });
            await packets.byForm({ hash: "", name: "a" });
            await packets.byUpload({ hash: "", name: "a" });
        }

        void main();
        """;

    [TypeScriptFact]
    public async Task No_Bytes_Are_No_Value_In_A_Query_And_A_Form()
    {
        // #237: the client sends the empty Base64 text as it is; what the server makes of it is a
        // limit of the wire format, pinned in BytesPremiseTests of the .NET generator's tests.
        var requests = RecordedRequests.Record(Files.Value, EmptyScript);
        await using var app = await RecordedRequests.HostAsync(BytesEcho.Startup.Configure);
        var http = app.GetTestClient();

        var answers = new List<string>();
        foreach (var request in requests)
        {
            using var message = new HttpRequestMessage(new HttpMethod(request.Method), request.Url);
            if (request.Form.Count > 0)
            {
                var content = new MultipartFormDataContent();
                foreach (var (key, value) in request.Form)
                    content.Add(new StringContent(value), key);
                message.Content = content;
            }
            using var response = await http.SendAsync(message);
            var form = string.Join("&", request.Form.Select(f => f.Key + "=" + f.Value));
            answers.Add($"{request.Method} {request.Url} {form} → {(int)response.StatusCode}{(response.IsSuccessStatusCode ? " " + await response.Content.ReadAsStringAsync() : "")}");
        }

        Assert.Equal(
            [
                "GET /packets/query?q=  → 400",
                "GET /packets/query?q=AQ%3D%3D&n=  → 400",
                "GET /packets/search?Hash=&Name=a  → 200 [\"none\",\"a\"]",
                "POST /packets/form hash=&name=a → 400",
                "POST /packets/upload hash=&name=a → 200 [\"none\",\"a\"]",
            ],
            answers);
    }

    private const string BodyScript = """
        import { createPacketsClient } from "./rest-client";
        import { ok, type HttpAdapter, type HttpResponse } from "./runtime/http-adapter";
        import type { Packet } from "./schema";

        const sample = __SAMPLE__;
        const bodies: unknown[] = [];
        const adapter: HttpAdapter = {
            async request(input) {
                if (typeof input.body === "string") bodies.push(JSON.parse(input.body));
                const text = input.path.endsWith("/sample") ? sample : input.path.endsWith("/raw") ? "\"AwIB\"" : "[]";
                return { status: 200, headers: { get: () => "application/json" }, text: async () => text, blob: async () => new Blob(), clone(this: HttpResponse): HttpResponse { return this; } };
            },
        };
        const packets = createPacketsClient(adapter);

        // What a caller does with the text: the bytes of a Base64 string.
        function bytes(text: string): number[] {
            return Array.from(atob(text), (c) => c.charCodeAt(0));
        }

        async function main(): Promise<void> {
            const packet: Packet = await ok(packets.sample());
            const read = {
                data: bytes(packet.data),
                maybe: packet.maybe,
                frozen: bytes(packet.frozen),
                buffer: bytes(packet.buffer),
                chunks: packet.chunks.map(bytes),
                listed: packet.listed,
                sparse: packet.sparse,
            };
            // What was received is sent back as it is.
            await packets.describe(packet);
            const reversed: string = await ok(packets.raw(btoa(String.fromCharCode(1, 2, 3))));
            console.log(JSON.stringify({ read, reversed: bytes(reversed), bodies }));
        }

        void main();
        """;

    [TypeScriptFact]
    public async Task Bytes_In_A_Json_Body_Are_Read_And_Sent_As_Base64_Text()
    {
        await using var app = await RecordedRequests.HostAsync(BytesEcho.Startup.Configure);
        var http = app.GetTestClient();
        var sample = await http.GetStringAsync("/packets/sample");

        var script = BodyScript.Replace("__SAMPLE__", JsonSerializer.Serialize(sample), StringComparison.Ordinal);
        var output = TypeScriptCheck.Run([.. Files.Value.Select(f => (f.RelativePath, f.Contents)), ("main.ts", script)], "main.ts");
        using var printed = JsonDocument.Parse(output);

        // What the client read of the server's JSON.
        Assert.Equal(
            """{"data":[251,255,254,0],"maybe":null,"frozen":[1,2,3],"buffer":[4,5],"chunks":[[1],[2,3]],"listed":[6,7],"sparse":[8,null]}""",
            printed.RootElement.GetProperty("read").GetRawText());
        Assert.Equal("[3,2,1]", printed.RootElement.GetProperty("reversed").GetRawText());

        // What the client sent is what the server reads as the same bytes.
        var bodies = printed.RootElement.GetProperty("bodies");
        using var described = await http.PostAsync("/packets/describe", new StringContent(bodies[0].GetRawText(), Encoding.UTF8, "application/json"));
        Assert.Equal(["FBFFFE00", "none", "010203", "0405", "01|0203", "0607", "8,null"], (await described.Content.ReadFromJsonAsync<string[]>())!);

        using var raw = await http.PostAsync("/packets/raw", new StringContent(bodies[1].GetRawText(), Encoding.UTF8, "application/json"));
        Assert.Equal("\"AwIB\"", await raw.Content.ReadAsStringAsync());
    }

    [Fact]
    public void Bytes_Are_A_String_In_A_Hub_Client_As_Well()
    {
        // The JSON hub protocol writes a byte[] with the same serializer.
        var compilation = Fixtures.SourceCompilation.Build("""
            using System.Threading.Tasks;
            using Microsoft.AspNetCore.SignalR;

            namespace MyApp;

            public interface IFeedClient { Task Chunk(byte[] data, byte[]? rest); }

            public sealed class FeedHub : Hub<IFeedClient>
            {
                public Task<byte[]> Send(byte[] data) => Task.FromResult(data);
            }
            """);
        var model = Roslyn.Extraction.SymbolExtractor.ExtractFromCompilation(compilation, new Roslyn.Extraction.ExtractionOptions
        {
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "MyApp",
            Target = "typescript",
        }).Model;
        var hub = TypeScriptGenerator.Generate(model, new GeneratorOptions { GeneratorVersion = "0.1.0-test", EmitBanner = false })
            .First(f => f.RelativePath == "hub-client.ts").Contents;

        Assert.Contains("send(data: string): Promise<string>;", hub);
        Assert.Contains("onChunk(handler: (data: string, rest: string | null) => void): Unsubscribe;", hub);
    }

    [TypeScriptFact]
    public void A_Number_Array_Is_No_Longer_Accepted_Where_The_Server_Has_Bytes()
        => TypeScriptCheck.AssertTypeChecks(
        [
            .. Files.Value.Select(f => (f.RelativePath, f.Contents)),
            ("consumer.ts", """
                import { createPacketsClient } from "./rest-client";
                import type { HttpAdapter } from "./runtime/http-adapter";

                export async function send(adapter: HttpAdapter): Promise<void> {
                    const packets = createPacketsClient(adapter);
                    // @ts-expect-error The server refuses an array of numbers for a byte[].
                    await packets.raw([1, 2, 3]);
                    // @ts-expect-error A value per byte is refused by model binding.
                    await packets.byQuery({ q: [1, 2, 3] });
                    await packets.byQuery({ q: "AQID" });
                }
                """),
        ]);
}
