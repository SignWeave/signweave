using System.Text.Json;
using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #232 for the TypeScript client: an action that answers a <c>string</c> is read the way the
/// server wrote it, as text or as a JSON string, whichever the response's content type says.
/// The backend is <see cref="InlineBackends.TextResponses"/>, listening on a local port; what it
/// writes is pinned by <c>TextResponsePremiseTests</c> in the .NET generator's tests. The script
/// calls it in Node through the adapter SignWeave ships, with the platform's own <c>fetch</c>:
/// once as the adapter sends a request, and once with <c>Accept: application/json</c>, where
/// MVC answers the same actions with JSON.
/// </summary>
public sealed class TextResponseRoundTripTests
{
    private const string Script = """
        import { createJsonTextClient, createPlainTextClient, createTextClient } from "./rest-client";
        import { createHttpAdapter } from "./runtime/http-client";
        import { ok } from "./runtime/http-adapter";

        async function run(accept: string | undefined) {
            const adapter = createHttpAdapter({ baseUrl: "__BASE__", headers: () => ({ Accept: accept }) });
            const text = createTextClient(adapter);
            const json = createJsonTextClient(adapter);
            const plain = createPlainTextClient(adapter);
            const calls: Record<string, () => Promise<unknown>> = {
                plain: () => ok(text.plain()),
                awaited: () => ok(text.awaited()),
                wrapped: () => ok(text.wrapped()),
                annotated: () => ok(text.annotated()),
                digits: () => ok(text.digits()),
                quoted: () => ok(text.quoted()),
                blank: () => ok(text.blank()),
                typed: () => ok(text.typed()),
                typedDigits: () => ok(text.typedDigits()),
                produces: () => ok(text.produces()),
                producesText: () => ok(text.producesText()),
                written: () => ok(text.written()),
                writtenJson: () => ok(text.writtenJson()),
                latin: () => ok(text.latin()),
                noString: () => ok(text.noString()),
                refused: () => text.refused(),
                found: () => text.found(1),
                notFound: () => text.found(0),
                union: () => text.union(1),
                noUnion: () => text.union(0),
                nothing: () => ok(text.nothing()),
                nothingWrapped: () => ok(text.nothingWrapped()),
                nothingTyped: () => ok(text.nothingTyped()),
                item: () => ok(text.item()),
                accepted: () => ok(text.accepted()),
                jsonPlain: () => ok(json.plain()),
                jsonNothing: () => ok(json.nothing()),
                plainPlain: () => ok(plain.plain()),
                plainWrapped: () => ok(plain.wrapped()),
                plainTyped: () => ok(plain.typed()),
                plainProduces: () => ok(plain.produces()),
            };
            const results: Record<string, unknown> = {};
            for (const [name, call] of Object.entries(calls)) {
                try {
                    results[name] = await call();
                } catch (error) {
                    results[name] = { threw: (error as Error).name };
                }
            }
            // Escaped, so that the console's encoding does not matter.
            console.log("RESULT " + JSON.stringify(results).replace(/[\u0080-\uffff]/g, (char) => "\\u" + char.charCodeAt(0).toString(16).padStart(4, "0")));
        }

        async function main() {
            await run(undefined);
            await run("application/json");
        }
        main();
        """;

    private static readonly Lazy<IReadOnlyList<EmittedFile>> Files = new(() => RecordedRequests.Generate(InlineBackend.Compile(InlineBackends.TextResponses)));

    [TypeScriptFact]
    public async Task A_String_Is_Read_As_The_Server_Wrote_It()
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.TextResponses, listen: true);

        // Node runs while the backend answers, so the test's thread must not wait for it.
        var output = await Task.Run(() => TypeScriptCheck.Run(
            [.. Files.Value.Select(file => (file.RelativePath, file.Contents)), ("main.ts", Script.Replace("__BASE__", backend.BaseUrl, StringComparison.Ordinal))],
            "main.ts"));
        var runs = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(line => line.StartsWith("RESULT ", StringComparison.Ordinal))
            .Select(line => JsonDocument.Parse(line["RESULT ".Length..]).RootElement.Clone())
            .ToList();
        Assert.Equal(2, runs.Count);

        // What the shipped adapter's requests accept: fetch's own default, and the header the options give.
        Assert.Equal("""["*/*"]""", runs[0].GetProperty("accepted").GetRawText());
        Assert.Equal("""["application/json"]""", runs[1].GetProperty("accepted").GetRawText());

        Assert.All(runs, run =>
        {
            string? Text(string name) => run.GetProperty(name) is { ValueKind: JsonValueKind.String } value ? value.GetString() : run.GetProperty(name).GetRawText();

            // Text, or JSON when the request accepts nothing else.
            Assert.Equal("plain", Text("plain"));
            Assert.Equal("awaited", Text("awaited"));
            Assert.Equal("wrapped", Text("wrapped"));
            Assert.Equal("annotated", Text("annotated"));
            Assert.Equal("plain", Text("plainPlain"));
            Assert.Equal("wrapped", Text("plainWrapped"));
            // Text that is JSON as well stays what the action returned: a string, not a number.
            Assert.Equal("123", Text("digits"));
            Assert.Equal("\"q\"", Text("quoted"));
            Assert.Equal("", Text("blank"));
            // Always JSON.
            Assert.Equal("typed", Text("typed"));
            Assert.Equal("123", Text("typedDigits"));
            Assert.Equal("produces", Text("produces"));
            Assert.Equal("plain", Text("jsonPlain"));
            Assert.Equal("typed", Text("plainTyped"));
            Assert.Equal("produces", Text("plainProduces"));
            Assert.Equal("content-json", Text("writtenJson"));
            // Always text.
            Assert.Equal("produces-text", Text("producesText"));
            Assert.Equal("content", Text("written"));
            // Text in the charset its content type names, which fetch's text() does not look at.
            Assert.Equal("gr\u00FC\u00DFe", Text("latin"));
            // JSON that is no string is refused, as in the .NET client.
            Assert.Equal("""{"threw":"TypeError"}""", Text("noString"));
            // A string in an error arm: text, or JSON when the request accepts nothing else.
            Assert.Equal("""{"status":400,"body":"refused"}""", Text("refused"));
            // Several arms.
            Assert.Equal("""{"status":200,"body":"found"}""", Text("found"));
            Assert.Equal("""{"status":200,"body":"union"}""", Text("union"));
            Assert.Equal(404, run.GetProperty("notFound").GetProperty("status").GetInt32());
            Assert.Equal("""{"status":404}""", Text("noUnion"));
            // null: MVC's 204 and a typed result's empty 200 have no body, and the action's
            // return type says that there may be none (#246).
            Assert.Equal("null", Text("nothing"));
            Assert.Equal("null", Text("nothingWrapped"));
            Assert.Equal("null", Text("nothingTyped"));
            Assert.Equal("null", Text("jsonNothing"));
            // A body that is no string is parsed as before.
            Assert.Equal("""{"id":1}""", Text("item"));
        });
    }
}
