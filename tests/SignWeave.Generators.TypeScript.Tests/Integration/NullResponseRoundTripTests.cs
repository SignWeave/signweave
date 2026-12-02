using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Formatters;
using Microsoft.Extensions.DependencyInjection;
using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #246 for the TypeScript client, against <see cref="InlineBackends.NullResponses"/> listening
/// on a local port, through the adapter SignWeave ships and the platform's <c>fetch</c>: where
/// the action's return type may be null, a 204, an empty 200 and the JSON <c>null</c> are all
/// <c>null</c>; where it may not, a response without the declared body is an error that says
/// what arrived. What the backend writes is pinned by <c>NullResponsePremiseTests</c> in the
/// .NET generator's tests.
/// </summary>
public sealed class NullResponseRoundTripTests
{
    // The assignments are checked by the compiler: null is in the types that may be null,
    // and in no other.
    private const string Script = """
        import { createMaybeClient, createObliviousClient } from "./rest-client";
        import type { Item } from "./schema";
        import { createHttpAdapter } from "./runtime/http-client";
        import { ok } from "./runtime/http-adapter";

        async function run(accept: string | undefined) {
            const adapter = createHttpAdapter({ baseUrl: "__BASE__", headers: () => ({ Accept: accept }) });
            const maybe = createMaybeClient(adapter);
            const oblivious = createObliviousClient(adapter);

            const types = async () => {
                const plain: Item | null = await ok(maybe.plain(1));
                const never: Item = await ok(maybe.never(1));
                const annotated: Item = await ok(maybe.annotated(1));
                const count: number | null = await ok(maybe.number(1));
                const text: string | null = await ok(maybe.text(1));
                const neverText: string = await ok(maybe.neverText(1));
                const list: Item[] | null = await ok(maybe.list(1));
                const item: Item | null = await ok(oblivious.item(1));
                const always: number = await ok(oblivious.number(1));
                const union = await maybe.union(1);
                if (!union.unexpected && union.status === 200) {
                    const body: Item | null = union.body;
                    // @ts-expect-error the body may be null
                    const sure: Item = union.body;
                    return [plain, never, annotated, count, text, neverText, list, item, always, body, sure];
                }
                // @ts-expect-error the value may be null
                const wrong: Item = plain;
                return [wrong];
            };

            const calls: Record<string, () => Promise<unknown>> = {
                plain: () => ok(maybe.plain(0)),
                awaited: () => ok(maybe.awaited(0)),
                valueTasked: () => ok(maybe.valueTasked(0)),
                wrapped: () => ok(maybe.wrapped(0)),
                awaitedWrapped: () => ok(maybe.awaitedWrapped(0)),
                typed: () => ok(maybe.typed(0)),
                union: () => maybe.union(0),
                noUnion: () => maybe.union(-1),
                number: () => ok(maybe.number(0)),
                typedNumber: () => ok(maybe.typedNumber(0)),
                text: () => ok(maybe.text(0)),
                typedText: () => ok(maybe.typedText(0)),
                list: () => ok(maybe.list(0)),
                obliviousItem: () => ok(oblivious.item(0)),
                obliviousText: () => ok(oblivious.text(0)),
                // Values.
                plainValue: () => ok(maybe.plain(7)),
                unionValue: () => maybe.union(7),
                numberValue: () => ok(maybe.number(7)),
                textValue: () => ok(maybe.text(7)),
                emptyText: () => ok(maybe.text(-1)),
                emptyTypedText: () => ok(maybe.typedText(-1)),
                emptyNeverText: () => ok(maybe.neverText(-1)),
                neverValue: () => ok(maybe.never(7)),
                // Null where the type has none.
                never: () => ok(maybe.never(0)),
                annotated: () => ok(maybe.annotated(0)),
                neverText: () => ok(maybe.neverText(0)),
                neverUnion: () => maybe.neverUnion(0),
                types,
            };
            const results: Record<string, unknown> = {};
            for (const [name, call] of Object.entries(calls)) {
                try {
                    results[name] = await call();
                } catch (error) {
                    results[name] = { threw: (error as Error).name, message: (error as Error).message };
                }
            }
            console.log("RESULT " + JSON.stringify(results));
        }

        async function main() {
            await run(undefined);
            await run("application/json");
        }
        main();
        """;

    private static readonly Lazy<IReadOnlyList<EmittedFile>> Files = new(() => RecordedRequests.Generate(InlineBackend.Compile(InlineBackends.NullResponses)));

    public enum NoContent
    {
        Default,
        KeepsNull,
        Removed,
    }

    private static Action<IServiceCollection>? Configure(NoContent formatter) => formatter switch
    {
        NoContent.KeepsNull => services => services.Configure<MvcOptions>(
            o => o.OutputFormatters.OfType<HttpNoContentOutputFormatter>().Single().TreatNullValueAsNoContent = false),
        NoContent.Removed => services => services.Configure<MvcOptions>(o => o.OutputFormatters.RemoveType<HttpNoContentOutputFormatter>()),
        _ => null,
    };

    [TypeScriptTheory]
    [InlineData(NoContent.Default)]
    [InlineData(NoContent.KeepsNull)]
    [InlineData(NoContent.Removed)]
    public async Task Null_Arrives_As_Null_Where_The_Return_Type_May_Be_Null_And_Is_An_Error_Where_Not(NoContent formatter)
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.NullResponses, Configure(formatter), listen: true);

        // Node runs while the backend answers, so the test's thread must not wait for it.
        var output = await Task.Run(() => TypeScriptCheck.Run(
            [.. Files.Value.Select(file => (file.RelativePath, file.Contents)), ("main.ts", Script.Replace("__BASE__", backend.BaseUrl, StringComparison.Ordinal))],
            "main.ts"));
        var runs = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(line => line.StartsWith("RESULT ", StringComparison.Ordinal))
            .Select(line => JsonDocument.Parse(line["RESULT ".Length..]).RootElement.Clone())
            .ToList();
        Assert.Equal(2, runs.Count);

        for (var i = 0; i < runs.Count; i++)
        {
            var (run, acceptsJson) = (runs[i], i == 1);
            string Raw(string name) => run.GetProperty(name).GetRawText();

            foreach (var name in new[] { "plain", "awaited", "valueTasked", "wrapped", "awaitedWrapped", "typed", "number", "typedNumber", "typedText", "list", "obliviousItem" })
                Assert.True(Raw(name) == "null", $"{name}: {Raw(name)}");
            Assert.Equal("""{"status":200,"body":null}""", Raw("union"));
            Assert.Equal("""{"status":404}""", Raw("noUnion"));

            // A null string is null, except where the server writes it like the empty string:
            // as text, without the no-content formatter.
            var nullText = formatter != NoContent.Default && !acceptsJson ? "\"\"" : "null";
            Assert.Equal(nullText, Raw("text"));
            Assert.Equal(nullText, Raw("obliviousText"));

            // Values, and the empty string, nullable or not.
            Assert.Equal("""{"id":7}""", Raw("plainValue"));
            Assert.Equal("""{"status":200,"body":{"id":7}}""", Raw("unionValue"));
            Assert.Equal("7", Raw("numberValue"));
            Assert.Equal("\"text\"", Raw("textValue"));
            Assert.Equal("\"\"", Raw("emptyText"));
            Assert.Equal("\"\"", Raw("emptyTypedText"));
            Assert.Equal("\"\"", Raw("emptyNeverText"));
            Assert.Equal("""{"id":7}""", Raw("neverValue"));

            // Null where the type has none: what MVC writes is 204, or the JSON null without the formatter.
            // A 204 the operation does not declare is the catch-all arm, which ok() throws (#292).
            var fromMvc = formatter == NoContent.Default
                ? """{"threw":"ApiError","message":"HTTP 204"}"""
                : """{"threw":"TypeError","message":"The response is the JSON null, where the operation declares a body that is not nullable."}""";
            Assert.Equal(fromMvc, Raw("never"));
            Assert.Equal(fromMvc, Raw("annotated"));
            // A typed result's empty 200, in a result with several arms.
            Assert.Equal("""{"threw":"SyntaxError","message":"The response has status 200 and no body, where the operation declares one."}""", Raw("neverUnion"));
            // A string: the 204 is an error; without the formatter null is written like "", or as the JSON null.
            Assert.Equal(formatter != NoContent.Default && !acceptsJson ? "\"\"" : fromMvc, Raw("neverText"));

            Assert.Equal(JsonValueKind.Array, run.GetProperty("types").ValueKind);
        }
    }
}
