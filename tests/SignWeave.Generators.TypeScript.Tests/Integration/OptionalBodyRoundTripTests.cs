using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #337 in the TypeScript family, against <see cref="InlineBackends.OptionalBodies"/>, the backend
/// of the .NET client's test of the same name: a body the server does not need may be left out or
/// be null, and then the request has neither a body nor a content type.
/// </summary>
public sealed class OptionalBodyRoundTripTests
{
    private static readonly Lazy<IReadOnlyList<EmittedFile>> Files = new(() => RecordedRequests.Generate(InlineBackend.Compile(InlineBackends.OptionalBodies)));

    private static string Rest => Files.Value.Single(f => f.RelativePath == "rest-client.ts").Contents;

    [Theory]
    [InlineData("poke(id: number, body?: LanternDraft | null, options?: RequestOptions)")]
    [InlineData("number(body?: number | null, ")]
    [InlineData("spotted(body?: Spot | null, ")]
    [InlineData("glowing(body?: Glow | null, ")]
    [InlineData("text(body?: string | null, ")]
    [InlineData("numbers(body?: number[] | null, ")]
    [InlineData("any(body?: unknown | null, ")]
    [InlineData("five(body?: number | null, ")]
    // The server needs these.
    [InlineData("strict(body: LanternDraft, ")]
    [InlineData("strictNumber(body: number, ")]
    [InlineData("allowed(body: LanternDraft, ")]
    [InlineData("refused(body: LanternDraft, ")]
    [InlineData("needed(body: LanternDraft, ")]
    [InlineData("asJson(body: LanternDraft, ")]
    public void The_Body_Is_Optional_Where_The_Server_Does_Not_Need_It(string signature)
        => Assert.Contains("    " + signature, Rest, StringComparison.Ordinal);

    /// <summary>
    /// The body keeps its place among the other parameters. TypeScript allows no <c>?</c> before
    /// a required parameter, so before a required params object the caller passes null or undefined.
    /// </summary>
    [Fact]
    public void The_Body_Keeps_Its_Place_Among_The_Parameters()
    {
        Assert.Contains(
            "    order(id: number, filter: Filter, body: LanternDraft | null | undefined, params: LanternsOrderParams, part?: string | null, options?: RequestOptions)",
            Rest, StringComparison.Ordinal);
        Assert.Contains(
            "    later(id: number, body?: LanternDraft | null, part?: string | null, params?: LanternsLaterParams, options?: RequestOptions)",
            Rest, StringComparison.Ordinal);
    }

    private const string Script = """
        import { createLanternsClient, createPlainClient } from "./rest-client";
        import type { LanternDraft } from "./schema";
        import { createHttpAdapter } from "./runtime/http-client";

        const seen: string[] = [];
        const adapter = createHttpAdapter({
            baseUrl: url,
            fetch: (target, init) => {
                seen.push(`${init.method} body ${"body" in init ? String(init.body) : "none"} headers ${JSON.stringify(init.headers)}`);
                return fetch(target, init);
            },
        });
        const lanterns = createLanternsClient(adapter);
        const plain = createPlainClient(adapter);
        const draft: LanternDraft = { Name: "Lina", Height: 3 };
        const signal = new AbortController().signal;

        async function print(call: Promise<{ status: unknown; body?: unknown }>): Promise<void> {
            const { status, body } = await call;
            console.log(`${String(status)} ${Array.isArray(body) ? String(body[0]) : "?"} | ${seen.pop() ?? ""}`);
        }

        async function main(): Promise<void> {
            // Calls written for the client that demanded every body.
            await print(lanterns.poke(1, draft));
            await print(lanterns.change(1, draft, { signal }));
            await print(lanterns.drop(1, draft));
            await print(lanterns.order(1, { Shade: 9 }, draft, { count: 2, key: "k", page: 3, trace: "t" }, "p"));
            await print(lanterns.later(1, draft, "p", { page: 3, trace: "t" }));
            // Without a body.
            await print(lanterns.poke(1));
            await print(lanterns.poke(1, null));
            await print(lanterns.change(1, undefined, { signal }));
            await print(lanterns.mend(1));
            await print(lanterns.drop(1));
            await print(lanterns.order(1, { Shade: 9 }, null, { count: 2, key: "k", page: 3, trace: "t" }, "p"));
            await print(lanterns.later(1, null, "p", { page: 3, trace: "t" }));
            await print(plain.poke());
            await print(lanterns.any());
            await print(lanterns.five());
            // A value that looks like none is one.
            await print(lanterns.number(0));
            await print(lanterns.switch(false));
            await print(lanterns.text(""));
            await print(lanterns.numbers([]));
        }

        void main();
        """;

    [TypeScriptFact]
    public async Task With_And_Without_A_Body()
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.OptionalBodies, listen: true);

        var output = await Task.Run(() => TypeScriptCheck.Run(
            [.. Files.Value.Select(f => (f.RelativePath, f.Contents)), ("main.ts", $"const url = \"{backend.BaseUrl}\";\n{Script}")], "main.ts"));

        const string Body = """{"Name":"Lina","Height":3}""";
        const string Json = """{"Content-Type":"application/json"}""";
        Assert.Equal(
            [
                $"200 {Body} [application/json] 1 | POST body {Body} headers {Json}",
                $"200 {Body} [application/json] 1 | PUT body {Body} headers {Json}",
                $"200 {Body} [application/json] 1 | DELETE body {Body} headers {Json}",
                $$"""200 {{Body}} [application/json] 1 9 2 k p 3 t | POST body {{Body}} headers {"Content-Type":"application/json","X-Key":"k","X-Trace":"t"}""",
                $$"""200 {{Body}} [application/json] 1 p 3 t | POST body {{Body}} headers {"Content-Type":"application/json","X-Trace":"t"}""",
                "200 none [no type] 1 | POST body none headers {}",
                "200 none [no type] 1 | POST body none headers {}",
                "200 none [no type] 1 | PUT body none headers {}",
                "200 none [no type] 1 | PATCH body none headers {}",
                "200 none [no type] 1 | DELETE body none headers {}",
                """200 none [no type] 1 9 2 k p 3 t | POST body none headers {"X-Key":"k","X-Trace":"t"}""",
                """200 none [no type] 1 p 3 t | POST body none headers {"X-Trace":"t"}""",
                "200 none [no type] | POST body none headers {}",
                "200 none [no type] | POST body none headers {}",
                "200 5 [no type] | POST body none headers {}",
                $"200 0 [application/json] | POST body 0 headers {Json}",
                $"200 false [application/json] | POST body false headers {Json}",
                $"200 \"\" [application/json] | POST body \"\" headers {Json}",
                $"200 [] [application/json] | POST body [] headers {Json}",
            ],
            output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }

    [ESLintFact]
    public void The_Client_Passes_The_Linter()
        => TypeScriptCheck.AssertPassesESLint(Files.Value.Select(f => (f.RelativePath, f.Contents)).ToList());

    /// <summary>A body that is left out is no <c>headers</c> member of the request an adapter gets, as for an operation without a body.</summary>
    [Fact]
    public void A_Request_Without_A_Body_Is_Written_As_One()
    {
        Assert.Contains("                ...(body != null ? { headers: { \"Content-Type\": \"application/json\" }, body: JSON.stringify(body) } : {}),\n", Rest, StringComparison.Ordinal);
        // A required body is written as before.
        Assert.Contains("                headers: { \"Content-Type\": \"application/json\" },\n                body: JSON.stringify(body),\n", Rest, StringComparison.Ordinal);
    }
}
