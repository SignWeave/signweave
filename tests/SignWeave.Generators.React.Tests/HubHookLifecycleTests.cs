using SignWeave.Roslyn.Extraction;
using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;
using Xunit;

namespace SignWeave.Generators.React.Tests;

/// <summary>
/// #166: the generated hub hook, run: rendered with <c>react-test-renderer</c> in Node against a
/// hosted hub (<see cref="HubBackends.Authorized"/>, whose <c>Who</c> answers the token's user).
/// The script is type-checked against the generated hook before it runs. It holds the hook to
/// what the Vue composable has: <c>start</c> and <c>stop</c>, a connection that starts when
/// <c>autoConnect</c> becomes true, the current token at every start, and its state.
/// </summary>
public sealed class HubHookLifecycleTests
{
    private const string Script = """
        import { createElement, act, StrictMode } from "react";
        import TestRenderer from "react-test-renderer";
        import { useSecureHub } from "./hooks/useSecureHub";
        import { refusedStatus } from "./hub-client";

        (globalThis as { IS_REACT_ACT_ENVIRONMENT?: boolean }).IS_REACT_ACT_ENVIRONMENT = true;

        const url = "__URL__";
        function print(...values: unknown[]): void {
            console.log(values.map(v => typeof v === "string" ? v : JSON.stringify(v)).join(" "));
        }

        type Hook = ReturnType<typeof useSecureHub>;
        let hook: Hook | undefined;
        function current(): Hook {
            if (!hook) throw new Error("not rendered");
            return hook;
        }
        function Probe(props: { autoConnect: boolean; token: string | undefined }) {
            hook = useSecureHub({
                url: url + "/hubs/secure",
                autoConnect: props.autoConnect,
                ...(props.token === undefined ? {} : { accessTokenFactory: () => props.token ?? "" }),
            });
            return null;
        }
        // Waits for a connection on a loaded machine too (#303), and fails instead of going on without it.
        async function settle(until: () => boolean): Promise<void> {
            for (const end = Date.now() + 30_000; !until();) {
                if (Date.now() > end) throw new Error("settle: gave up after 30 s on " + until.toString());
                await act(async () => { await new Promise(resolve => setTimeout(resolve, 20)); });
            }
        }

        let renderer: TestRenderer.ReactTestRenderer | undefined;

        async function main(): Promise<void> {
            await act(async () => { renderer = TestRenderer.create(createElement(Probe, { autoConnect: false, token: "ann" })); });
            print("created", current().state, current().client === null);

            await act(async () => { await current().start(); });
            print("started", current().state, await current().client!.who());

            await act(async () => { await current().stop(); });
            await settle(() => current().state === "Disconnected");
            // A stopped connection has no client, as in the Vue composable.
            print("stopped", current().state, current().client === null);

            // A new token is read when the connection starts again.
            await act(async () => { renderer!.update(createElement(Probe, { autoConnect: false, token: "bob" })); });
            await act(async () => { await current().start(); });
            print("restarted", await current().client!.who());
            // A second start of a started connection does nothing.
            await act(async () => { await current().start(); });
            print("again", current().state, current().error === null);

            await act(async () => { await current().stop(); });
            await settle(() => current().state === "Disconnected");

            // autoConnect becoming true starts the connection.
            await act(async () => { renderer!.update(createElement(Probe, { autoConnect: true, token: "cyd" })); });
            await settle(() => current().state === "Connected" && current().client !== null);
            print("auto", current().state, await current().client!.who());

            // Without a token the server refuses the connection: the hook keeps the error.
            await act(async () => { renderer!.update(createElement(Probe, { autoConnect: false, token: undefined })); });
            await act(async () => { await current().stop(); });
            await settle(() => current().state === "Disconnected");
            await act(async () => { await current().start(); });
            print("refused", current().state, refusedStatus(current().error));

            // A second start while the first connects is the first: it resolves when the connection is up.
            await act(async () => { renderer!.update(createElement(Probe, { autoConnect: false, token: "dan" })); });
            let first: Promise<void> | undefined;
            await act(async () => { first = current().start(); });
            print("connecting", current().state);
            await act(async () => {
                const second = current().start();
                print("same start", second === first);
                await second;
            });
            print("second start", current().state, current().error === null, await current().client!.who());

            // A stop while the connection starts is no error.
            await act(async () => { await current().stop(); });
            await settle(() => current().state === "Disconnected");
            await act(async () => {
                const starting = current().start();
                await current().stop();
                await starting;
            });
            await settle(() => current().state === "Disconnected");
            print("stopped while connecting", current().state, current().error === null, current().client === null);

            await act(async () => { renderer!.unmount(); });
            print("unmounted");

            // StrictMode mounts, unmounts and mounts again: the connection of the second mount is up.
            await act(async () => { renderer = TestRenderer.create(createElement(StrictMode, null, createElement(Probe, { autoConnect: true, token: "eve" }))); });
            await settle(() => current().state === "Connected" && current().client !== null);
            print("strict", current().state, current().error === null, await current().client!.who());
            await act(async () => { renderer!.unmount(); });

            // An unmount while the connection starts leaves nothing behind.
            await act(async () => {
                renderer = TestRenderer.create(createElement(Probe, { autoConnect: true, token: "fay" }));
            });
            await act(async () => { renderer!.unmount(); });
            await new Promise(resolve => setTimeout(resolve, 200));
            print("unmounted while connecting");
        }

        // Whatever failed, the hook's connection closes with the component, so that Node exits and the output shows the failure (#303).
        main()
            .catch((e: unknown) => print("failed:", e instanceof Error ? e.message : e))
            .finally(async () => { await act(async () => { renderer?.unmount(); }); });
        """;

    [TypeScriptFact]
    public async Task The_Hook_Starts_Stops_And_Restarts_With_The_Current_Token()
    {
        var compilation = InlineBackend.Compile(HubBackends.Authorized);
        var extraction = SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Backend",
            Target = "react",
        });
        var files = ReactGenerator.Generate(extraction.Model, new GeneratorOptions { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", EmitBanner = false });
        await using var backend = await InlineBackend.HostAsync(HubBackends.Authorized, listen: true);

        var output = await Task.Run(() => TypeScriptCheck.Run(
            [.. files.Select(f => (f.RelativePath, f.Contents)), ("main.ts", Script.Replace("__URL__", backend.BaseUrl, StringComparison.Ordinal))],
            "main.ts"));

        Assert.Equal(
            [
                "created Disconnected true",
                "started Connected ann",
                "stopped Disconnected true",
                "restarted bob",
                "again Connected true",
                "auto Connected cyd",
                "refused Disconnected 401",
                "connecting Connecting",
                "same start true",
                "second start Connected true dan",
                "stopped while connecting Disconnected true true",
                "unmounted",
                "strict Connected true eve",
                "unmounted while connecting",
            ],
            // SignalR logs to the console at its default level, which the hook does not change; the
            // renderer warns that it is deprecated in React 19, where it still works.
            output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(l => !l.StartsWith('[') && !l.StartsWith("react-test-renderer is deprecated", StringComparison.Ordinal)));
    }
}
