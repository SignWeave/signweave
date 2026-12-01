using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #269: a success arm with a typed body next to one nobody declares
/// (<see cref="InlineBackends.MixedUntyped"/>). The arm is read by its content type, so its body is
/// <c>unknown</c> and may be absent; the typed form is no form of its own (<c>SW2004</c>). Alone and
/// next to another arm, type-checked with the repository's strict settings and run against the
/// hosted backend.
/// </summary>
public sealed class MixedUntypedRoundTripTests
{
    private const string CatchAll = " | { status: number; body: string; json?: unknown; unexpected: true }>;";

    private static readonly Lazy<IReadOnlyList<EmittedFile>> Files = new(() => RecordedRequests.Generate(InlineBackend.Compile(InlineBackends.MixedUntyped)));

    private static string Client => Files.Value.Single(f => f.RelativePath == "rest-client.ts").Contents;

    [Fact]
    public void The_Arm_Has_An_Unknown_Body_That_May_Be_Absent()
    {
        Assert.Contains("alone(id: number, options?: RequestOptions): Promise<{ status: 200; body?: unknown; unexpected?: false }" + CatchAll, Client, StringComparison.Ordinal);
        Assert.Contains("next(id: number, options?: RequestOptions): Promise<{ status: 200; body?: unknown; unexpected?: false } | { status: 404; unexpected?: false }" + CatchAll, Client, StringComparison.Ordinal);
    }

    // The shipped adapter against the backend on a local port: an empty body is read as the
    // platform delivers it, with its headers.
    private const string Script = """
        import { createMixedClient } from "./rest-client";
        import { createHttpAdapter } from "./runtime/http-client";

        const mixed = createMixedClient(createHttpAdapter({ baseUrl: url }));

        async function main(): Promise<void> {
            for (const id of [1, 2, 3]) {
                const r = await mixed.alone(id);
                const body: unknown = r.unexpected ? r.body : r.body;
                console.log(JSON.stringify({ status: r.status, body: body ?? "none" }));
            }
            for (const id of [1, 2, 3, 9]) console.log(JSON.stringify(await mixed.next(id)));
        }

        main().catch((e: unknown) => console.log("failed: " + String(e)));
        """;

    [TypeScriptFact(Timeout = 60_000)]
    public async Task A_Typed_Body_Other_Json_And_No_Body_Arrive()
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.MixedUntyped, listen: true);
        var script = $"const url = \"{backend.BaseUrl}\";\n" + Script;

        var output = await Task.Run(() => TypeScriptCheck.Run([.. Files.Value.Select(f => (f.RelativePath, f.Contents)), ("main.ts", script)], "main.ts"));

        Assert.Equal(
            [
                """{"status":200,"body":{"label":"top"}}""",
                """{"status":200,"body":{"name":"round","radius":2}}""",
                """{"status":200,"body":"none"}""",
                """{"status":200,"body":{"label":"top"}}""",
                """{"status":200,"body":{"name":"round","radius":2}}""",
                """{"status":200}""",
                """{"status":404}""",
            ],
            output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }
}
