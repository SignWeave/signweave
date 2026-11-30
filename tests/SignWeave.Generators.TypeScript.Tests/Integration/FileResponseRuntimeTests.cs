using System.Text.Json;
using SignWeave.Core.IR;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #219, ADR 0034: <c>fileResponse</c> of the runtime, run in Node. One script runs every case
/// and prints one JSON object; each test reads its part.
/// </summary>
public sealed class FileResponseRuntimeTests
{
    private const string Script = """
        import { fileResponse, type HttpResponse } from "./runtime/http-adapter";

        let blobs = 0;

        /** A response as an adapter without a stream gives it: the four members of ADR 0026. */
        function plain(text: string, headers: Record<string, string>): HttpResponse {
            const lower = Object.fromEntries(Object.entries(headers).map(([name, value]) => [name.toLowerCase(), value]));
            return {
                status: 200,
                headers: { get: (name) => lower[name.toLowerCase()] ?? null },
                text: async () => text,
                blob: async () => {
                    blobs++;
                    return new Blob([text], { type: lower["content-type"] ?? "" });
                },
                clone: () => plain(text, headers),
            };
        }

        const named = (disposition: string): string | null => fileResponse(plain("", { "Content-Disposition": disposition })).fileName ?? null;
        const read = (stream: ReadableStream<Uint8Array>): Promise<string> => new Response(stream).text();
        const failure = (e: unknown): string => (e instanceof Error ? `${e.name}: ${e.message}` : String(e));

        async function main(): Promise<void> {
            const out: Record<string, unknown> = {};

            out["names"] = {
                quoted: named("attachment; filename=\"report.csv\""),
                unquoted: named("attachment; filename=report.csv"),
                encoded: named("attachment; filename=\"fallback.csv\"; filename*=UTF-8''%C3%BCbersicht%20final.csv"),
                encodedOnly: named("attachment; filename*=UTF-8''only%20this.txt"),
                malformed: named("attachment; filename=\"plain.csv\"; filename*=UTF-8''%E0%A4%A"),
                inline: named("inline"),
                // RFC 6266 4.3: only the last path segment, whichever separator.
                traversal: named("attachment; filename*=UTF-8''..%2F..%2Fetc%2Fpasswd"),
                backslashes: named("attachment; filename=..\\..\\boot.ini"),
                encodedBackslashes: named("attachment; filename*=UTF-8''C%3A%5Cdir%5Cnotes.txt"),
                quotedPath: named("attachment; filename=\"C:\\dir\\file.txt\""),
                onlyADirectory: named("attachment; filename=\"dir/\""),
                dots: named("attachment; filename*=UTF-8''dir%2F.."),
                // Parameters are told apart properly.
                otherParameter: named("attachment; x-filename=\"no\"; filename=\"yes.txt\""),
                insideQuotes: named("attachment; filename=\"a;filename*=UTF-8''hack.txt\""),
                escapedQuote: named("attachment; filename=\"a\\\"b;c.txt\""),
                upperCase: named("ATTACHMENT; FILENAME=report.csv"),
                extendedFirst: named("attachment; filename*=UTF-8''new.csv; filename=\"old.csv\""),
                none: fileResponse(plain("", {})).fileName ?? null,
            };

            const sized = (length: string | undefined, encoding?: string): number | null =>
                fileResponse(plain("", { ...(length !== undefined && { "Content-Length": length }), ...(encoding !== undefined && { "Content-Encoding": encoding }) })).size ?? null;
            out["sizes"] = {
                given: sized("17"), zero: sized("0"), none: sized(undefined), text: sized("many"), negative: sized("-1"),
                tooLarge: sized("9007199254740993"), compressed: sized("133", "gzip"), identity: sized("133", "identity"),
            };

            out["contentTypes"] = {
                given: fileResponse(plain("", { "Content-Type": "text/csv; charset=utf-8" })).contentType,
                none: fileResponse(plain("", {})).contentType,
            };

            // Nothing is read until the caller asks.
            blobs = 0;
            const untouched = fileResponse(plain("abc", { "Content-Type": "text/plain", "Content-Disposition": "attachment; filename=a.txt" }));
            out["lazy"] = blobs;

            // Without a stream from the adapter: the Blob's stream.
            out["streamWithoutBody"] = { text: await read(untouched.stream()), blobs };

            // With one: the adapter's stream itself, and no Blob.
            blobs = 0;
            const response = new Response("streamed", { headers: { "Content-Type": "text/plain", "Content-Length": "8" } });
            const streamed = fileResponse(response);
            const stream = streamed.stream();
            out["streamWithBody"] = { same: stream === response.body, text: await read(stream), size: streamed.size ?? null, blobs };

            // A body of null (a fetch response without content) is no stream either.
            const empty = fileResponse({ ...plain("", {}), body: null });
            out["streamWithNullBody"] = await read(empty.stream());

            // blob(): a File with the name, the content type as its type.
            const file = await fileResponse(plain("abc", { "Content-Type": "text/plain", "Content-Disposition": "attachment; filename=a.txt" })).blob();
            const nameless = await fileResponse(plain("abc", { "Content-Type": "text/plain" })).blob();
            out["blob"] = {
                isFile: file instanceof File,
                name: file instanceof File ? file.name : null,
                type: file.type,
                text: await file.text(),
                namelessIsFile: nameless instanceof File,
                namelessType: nameless.type,
            };

            // The body is read once.
            const once = fileResponse(plain("abc", {}));
            once.stream();
            const twice = fileResponse(plain("abc", {}));
            await twice.blob();
            out["once"] = {
                blobAfterStream: await once.blob().then(() => "read", failure),
                streamAfterStream: (() => { try { once.stream(); return "read"; } catch (e) { return failure(e); } })(),
                streamAfterBlob: (() => { try { twice.stream(); return "read"; } catch (e) { return failure(e); } })(),
            };

            // A stream that is cancelled before anything was read never reads the Blob.
            blobs = 0;
            await fileResponse(plain("abc", {})).stream().cancel();
            out["cancelled"] = blobs;

            // ASCII only: the test reads this in whatever encoding the console has.
            console.log(JSON.stringify(out).replace(/[^\x20-\x7e]/g, (c) => "\\u" + c.charCodeAt(0).toString(16).padStart(4, "0")));
        }

        main().catch((e: unknown) => {
            console.error(e);
            throw e;
        });
        """;

    private static readonly Lazy<JsonElement> Results = new(Run);

    private static JsonElement Run()
    {
        var model = new Model
        {
            Header = new ModelHeader { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", SourceProjectName = "Test" },
            Types = [],
            Hubs = [],
            // The runtime files are generated with a REST client only (#224).
            Rest = [new RestResource { Name = "Files", RoutePrefix = "files", Operations = [], Filter = FilterMetadata.Empty }],
            Serialization = new SerializationContext
            {
                Rest = new JsonContext { PropertyNaming = NamingConvention.CamelCase, DefaultEnumNaming = NamingConvention.AsWritten },
                SignalR = new JsonContext { PropertyNaming = NamingConvention.CamelCase, DefaultEnumNaming = NamingConvention.AsWritten },
            },
        };
        var runtime = TypeScriptGenerator.Generate(model, new GeneratorOptions { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", EmitBanner = false })
            .Where(file => file.RelativePath.StartsWith("runtime/", StringComparison.Ordinal));

        var output = TypeScriptCheck.Run([.. runtime.Select(file => (file.RelativePath, file.Contents)), ("main.ts", Script)], "main.ts");
        return JsonDocument.Parse(output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)[^1]).RootElement.Clone();
    }

    private static JsonElement Result(string name) => Results.Value.GetProperty(name);

    [TypeScriptFact]
    public void The_File_Name_Comes_From_Content_Disposition()
    {
        var names = Result("names");

        Assert.Equal("report.csv", names.GetProperty("quoted").GetString());
        Assert.Equal("report.csv", names.GetProperty("unquoted").GetString());
        // RFC 6266: filename* wins over filename, and is percent-decoded.
        Assert.Equal("übersicht final.csv", names.GetProperty("encoded").GetString());
        Assert.Equal("only this.txt", names.GetProperty("encodedOnly").GetString());
        Assert.Equal("plain.csv", names.GetProperty("malformed").GetString());
        Assert.Equal(JsonValueKind.Null, names.GetProperty("inline").ValueKind);
        Assert.Equal(JsonValueKind.Null, names.GetProperty("none").ValueKind);
    }

    [TypeScriptFact]
    public void The_File_Name_Is_The_Last_Path_Segment()
    {
        // RFC 6266 4.3: a name with a path would let the server choose where a caller saves the file.
        var names = Result("names");

        Assert.Equal("passwd", names.GetProperty("traversal").GetString());
        Assert.Equal("boot.ini", names.GetProperty("backslashes").GetString());
        Assert.Equal("notes.txt", names.GetProperty("encodedBackslashes").GetString());
        Assert.Equal("file.txt", names.GetProperty("quotedPath").GetString());
        Assert.Equal(JsonValueKind.Null, names.GetProperty("onlyADirectory").ValueKind);
        Assert.Equal(JsonValueKind.Null, names.GetProperty("dots").ValueKind);
    }

    [TypeScriptFact]
    public void The_Parameters_Of_Content_Disposition_Are_Told_Apart()
    {
        var names = Result("names");

        Assert.Equal("yes.txt", names.GetProperty("otherParameter").GetString());
        // A ";" and a parameter name inside a quoted string are part of the value.
        Assert.Equal("a;filename*=UTF-8''hack.txt", names.GetProperty("insideQuotes").GetString());
        Assert.Equal("a\"b;c.txt", names.GetProperty("escapedQuote").GetString());
        Assert.Equal("report.csv", names.GetProperty("upperCase").GetString());
        Assert.Equal("new.csv", names.GetProperty("extendedFirst").GetString());
    }

    [TypeScriptFact]
    public void The_Size_Is_Unknown_For_A_Compressed_Response_And_For_A_Length_No_Number_Holds()
    {
        var sizes = Result("sizes");

        // Content-Length counts the compressed bytes, not the file's.
        Assert.Equal(JsonValueKind.Null, sizes.GetProperty("compressed").ValueKind);
        Assert.Equal(133, sizes.GetProperty("identity").GetInt32());
        Assert.Equal(JsonValueKind.Null, sizes.GetProperty("tooLarge").ValueKind);
    }

    [TypeScriptFact]
    public void The_Size_Comes_From_Content_Length()
    {
        var sizes = Result("sizes");

        Assert.Equal(17, sizes.GetProperty("given").GetInt32());
        Assert.Equal(0, sizes.GetProperty("zero").GetInt32());
        Assert.Equal(JsonValueKind.Null, sizes.GetProperty("none").ValueKind);
        Assert.Equal(JsonValueKind.Null, sizes.GetProperty("text").ValueKind);
        Assert.Equal(JsonValueKind.Null, sizes.GetProperty("negative").ValueKind);
    }

    [TypeScriptFact]
    public void The_Content_Type_Is_The_Header_Or_Null()
    {
        Assert.Equal("text/csv; charset=utf-8", Result("contentTypes").GetProperty("given").GetString());
        Assert.Equal(JsonValueKind.Null, Result("contentTypes").GetProperty("none").ValueKind);
    }

    [TypeScriptFact]
    public void The_Body_Is_Not_Read_Before_The_Caller_Asks()
        => Assert.Equal(0, Result("lazy").GetInt32());

    [TypeScriptFact]
    public void Without_A_Stream_From_The_Adapter_Stream_Is_The_Blobs_Stream()
    {
        Assert.Equal("abc", Result("streamWithoutBody").GetProperty("text").GetString());
        Assert.Equal(1, Result("streamWithoutBody").GetProperty("blobs").GetInt32());
        Assert.Equal("", Result("streamWithNullBody").GetString());
    }

    [TypeScriptFact]
    public void With_A_Stream_From_The_Adapter_Stream_Is_That_Stream()
    {
        var result = Result("streamWithBody");

        Assert.True(result.GetProperty("same").GetBoolean());
        Assert.Equal("streamed", result.GetProperty("text").GetString());
        Assert.Equal(8, result.GetProperty("size").GetInt32());
        Assert.Equal(0, result.GetProperty("blobs").GetInt32());
    }

    [TypeScriptFact]
    public void Blob_Is_A_File_With_The_Name_Where_The_Response_Names_One()
    {
        var blob = Result("blob");

        Assert.True(blob.GetProperty("isFile").GetBoolean());
        Assert.Equal("a.txt", blob.GetProperty("name").GetString());
        Assert.Equal("text/plain", blob.GetProperty("type").GetString());
        Assert.Equal("abc", blob.GetProperty("text").GetString());
        Assert.False(blob.GetProperty("namelessIsFile").GetBoolean());
        Assert.Equal("text/plain", blob.GetProperty("namelessType").GetString());
    }

    [TypeScriptFact]
    public void The_Body_Is_Read_Once()
    {
        var once = Result("once");

        Assert.StartsWith("TypeError: The body of a FileResponse can be read only once.", once.GetProperty("blobAfterStream").GetString());
        Assert.StartsWith("TypeError", once.GetProperty("streamAfterStream").GetString());
        Assert.StartsWith("TypeError", once.GetProperty("streamAfterBlob").GetString());
    }

    [TypeScriptFact]
    public void A_Stream_Cancelled_Before_It_Was_Read_Reads_No_Blob()
        => Assert.Equal(0, Result("cancelled").GetInt32());
}
