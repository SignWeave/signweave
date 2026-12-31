using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #268, #272: an action whose signature or attributes show that it streams server-sent events has
/// a member with its URL only in the TypeScript client, with warning <c>SW2019</c>. One that only its code makes a
/// stream is generated, and its methods never read an event stream: not as the body of a method
/// without a result, not as an untyped body, not in the catch-all arm and not for an ApiError.
/// The backend is <see cref="InlineBackends.Streams"/> on a local port; the client runs in Node
/// with the shipped adapter on <c>fetch</c>.
/// </summary>
public sealed class StreamingRoundTripTests
{
    private static readonly Lazy<IReadOnlyList<EmittedFile>> Files = new(() => RecordedRequests.Generate(InlineBackend.Compile(InlineBackends.Streams)));

    [Fact]
    public void A_Detected_Stream_Has_A_Url_Only()
    {
        var client = Files.Value.First(f => f.RelativePath == "rest-client.ts").Contents;
        var schema = Files.Value.First(f => f.RelativePath == "schema.ts").Contents;

        // No method and no operation constant: a member with url only (#272).
        foreach (var name in new[] { "ticks", "events", "eventsLater", "eventsOrNone", "typed", "ticksOrNone", "filtered" })
        {
            Assert.DoesNotContain($"    {name}(", client);
            Assert.DoesNotContain($"operation$streams${name} ", client);
            Assert.Contains($"    {name}: {{ url(", client);
        }
        Assert.Contains("    ticks: { url(params?: StreamsTicksParams): string };", client);
        // The body of a stream is none of the client's: url takes the route values and the query.
        Assert.Contains("    filtered: { url(): string };", client);
        // A controller whose only action streams has a client of url members, here and in the entry point.
        Assert.Contains("export interface FeedClient {\n}", client);
        Assert.Contains("    get: { url(): string };", client);
        Assert.Contains("readonly feed: restClients.FeedClientWithUrls;", Files.Value.First(f => f.RelativePath == "client.ts").Contents);
        Assert.DoesNotContain("Tick", schema);
        Assert.DoesNotContain("Filter", schema);
        Assert.Contains("hidden(params?: StreamsHiddenParams, options?: RequestOptions): Promise<ApiResponseNoBody<200> | UnexpectedResponse>;", client);
        Assert.Contains("numbers(options?: RequestOptions): Promise<ApiResponse<200, number[]> | UnexpectedResponse>;", client);
    }

    private const string Script = """
        import { createStreamsClient } from "./rest-client";
        import { ApiError, ok, type HttpAdapter, type HttpResponse } from "./runtime/http-adapter";
        import { createHttpAdapter } from "./runtime/http-client";

        const responses: HttpResponse[] = [];
        const inner = createHttpAdapter({ baseUrl: url });
        const adapter: HttpAdapter = {
            async request(input) {
                const response = await inner.request(input);
                responses.push(response);
                return response;
            },
        };
        const api = createStreamsClient(adapter);
        const node = globalThis as unknown as { process: { exit(code: number): never } };
        const timeout = new Promise<string>(resolve => (setTimeout(() => resolve("timed out"), 10_000) as unknown as { unref(): void }).unref());

        async function call(name: string, method: () => Promise<unknown>): Promise<void> {
            const before = responses.length;
            let value: unknown;
            try {
                value = await Promise.race([method(), timeout]);
            } catch (e) {
                // An ApiError of the catch-all arm: its text.
                const text = e instanceof ApiError && e.response.unexpected ? e.response.body : undefined;
                value = "threw " + (e instanceof Error ? `${e.name} ${JSON.stringify(text)}` : String(e));
            }
            const response = responses[before] as unknown as Response | undefined;
            console.log(name, JSON.stringify(value ?? null), response?.bodyUsed ?? "no response");
        }

        async function main(): Promise<void> {
            // A method without a body, through ok(), and the ApiError ok() throws (#292).
            await call("hidden", () => ok(api.hidden()));
            await call("hidden 500", () => ok(api.hidden({ code: 500 })));
            // An untyped success, a declared error arm, and the catch-all arm.
            await call("hiddenArm", () => api.hiddenArm());
            await call("hiddenArm 404", () => api.hiddenArm({ code: 404 }));
            await call("hiddenArm 500", () => api.hiddenArm({ code: 500 }));
            await call("numbers", () => ok(api.numbers()));
        }

        // Every stream is let go of: Node ends by itself. The exit stops a run that would not.
        main().catch((e: unknown) => console.log("failed:", e instanceof Error ? e.message : e)).finally(() => (setTimeout(() => node.process.exit(0), 10_000) as unknown as { unref(): void }).unref());
        """;

    [TypeScriptFact(Timeout = 120_000)]
    public async Task An_Event_Stream_Is_Never_Read()
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.Streams, listen: true);
        var script = $"const url = \"{backend.BaseUrl}\";\n" + Script;

        var output = await Task.Run(() => TypeScriptCheck.Run([.. Files.Value.Select(f => (f.RelativePath, f.Contents)), ("main.ts", script)], "main.ts"));

        Assert.Equal(
            [
                "hidden null true",
                """hidden 500 "threw ApiError \"\"" true""",
                """hiddenArm {"status":200} true""",
                """hiddenArm 404 {"status":404} true""",
                """hiddenArm 500 {"status":500,"body":"","unexpected":true} true""",
                "numbers [1,2,3] true",
            ],
            output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }
}
