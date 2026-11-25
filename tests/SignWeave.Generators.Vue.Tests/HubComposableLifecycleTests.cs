using SignWeave.Roslyn.Extraction;
using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;
using Xunit;

namespace SignWeave.Generators.Vue.Tests;

/// <summary>
/// #166: the generated hub composable, run in Node in an <c>effectScope</c> against a hosted hub
/// (<see cref="HubBackends.Authorized"/>, whose <c>Who</c> answers the token's user). It has the
/// React hook's semantics: <c>Connecting</c> while it starts, a second <c>start</c> that is the
/// first, no client on a stopped connection, and no error for a stop the caller asked for.
/// </summary>
public sealed class HubComposableLifecycleTests
{
    private const string Script = """
        import { effectScope } from "vue";
        import { useSecureHub } from "./composables/useSecureHub";

        const url = "__URL__";
        function print(...values: unknown[]): void {
            console.log(values.map(v => typeof v === "string" ? v : JSON.stringify(v)).join(" "));
        }

        async function main(): Promise<void> {
            const scope = effectScope();
            let token = "ann";
            const hub = scope.run(() => useSecureHub({ url: url + "/hubs/secure", autoConnect: false, accessTokenFactory: () => token }))!;
            print("created", hub.state.value, hub.client.value === null);

            const first = hub.start();
            print("connecting", hub.state.value);
            const second = hub.start();
            print("same start", first === second);
            await second;
            print("started", hub.state.value, hub.error.value === null, await hub.client.value!.who());

            await hub.start();
            print("again", hub.state.value, hub.error.value === null);

            await hub.stop();
            print("stopped", hub.state.value, hub.client.value === null, hub.error.value === null);

            token = "bob";
            await hub.start();
            print("restarted", await hub.client.value!.who());
            await hub.stop();

            const starting = hub.start();
            await hub.stop();
            await starting;
            print("stopped while connecting", hub.state.value, hub.error.value === null, hub.client.value === null);

            scope.stop();
            print("disposed");
        }

        main().catch((e: unknown) => print("failed:", e instanceof Error ? e.message : e));
        """;

    [TypeScriptFact]
    public async Task The_Composable_Starts_Stops_And_Restarts_With_The_Current_Token()
    {
        var extraction = SymbolExtractor.ExtractFromCompilation(InlineBackend.Compile(HubBackends.Authorized), new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Backend",
            Target = "vue",
        });
        var files = VueGenerator.Generate(extraction.Model, new GeneratorOptions { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", EmitBanner = false });
        await using var backend = await InlineBackend.HostAsync(HubBackends.Authorized, listen: true);

        var output = await Task.Run(() => TypeScriptCheck.Run(
            [.. files.Select(f => (f.RelativePath, f.Contents)), ("main.ts", Script.Replace("__URL__", backend.BaseUrl, StringComparison.Ordinal))],
            "main.ts"));

        Assert.Equal(
            [
                "created Disconnected true",
                "connecting Connecting",
                "same start true",
                "started Connected true ann",
                "again Connected true",
                "stopped Disconnected true true",
                "restarted bob",
                "stopped while connecting Disconnected true true",
                "disposed",
            ],
            // SignalR logs to the console at its default level, which the composable does not change.
            output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(l => !l.StartsWith('[')));
    }
}
