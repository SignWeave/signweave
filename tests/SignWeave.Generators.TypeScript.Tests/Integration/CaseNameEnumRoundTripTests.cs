using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #311: an enum whose member names differ only in case (<c>Mode</c>, <c>mode</c>, <c>MODE</c>).
/// Model binding reads a name without regard to case and takes the first member that matches,
/// so the client sends the member's number at every place; the caller still passes the name it
/// holds. What the framework does is pinned by <c>CaseNameEnumTests</c> in the .NET generator's tests.
/// </summary>
public sealed class CaseNameEnumRoundTripTests
{
    private static readonly Lazy<IReadOnlyList<EmittedFile>> Files = new(() => RecordedRequests.Generate(InlineBackend.Compile(InlineBackends.CaseNames)));

    private const string Script = """
        import { createCsClient } from "./rest-client";
        import { adapter } from "./recorder";
        import { ok } from "./runtime/http-adapter";
        import type { HolderInput } from "./schema";

        async function main(): Promise<void> {
            const cs = createCsClient(adapter);
            console.log("RESULT " + JSON.stringify([cs.r.url("mode"), await ok(cs.r("mode"))]));
            console.log("RESULT " + JSON.stringify([cs.q.url({ v: "mode", n: "MODE", f: "read" }), await ok(cs.q({ v: "mode", n: "MODE", f: "read" }))]));
            console.log("RESULT " + JSON.stringify(await ok(cs.h({ v: "MODE" }))));
            const holder: HolderInput = { v: "mode", n: "MODE", in: { v: "mode" }, l: ["mode", "MODE"], f: "read, Write" };
            console.log("RESULT " + JSON.stringify([cs.o.url(holder), await ok(cs.o(holder))]));
            console.log("RESULT " + JSON.stringify([cs.d.url({ m: { mode: "MODE" } }), await ok(cs.d({ m: { mode: "MODE" } }))]));
            console.log("RESULT " + JSON.stringify(await ok(cs.f({ v: "mode", f: "read", n: "MODE", in: { v: "mode" }, l: ["MODE"] }))));
            console.log("RESULT " + JSON.stringify(await ok(cs.fD({ m: { mode: "MODE" } }))));
            // A route constraint that only a name passes: the name is all that gets through.
            console.log("RESULT " + JSON.stringify([cs.a.url("mode"), await ok(cs.a("mode"))]));
        }

        void main();
        """;

    [TypeScriptFact]
    public async Task The_Client_Sends_The_Number_At_Every_Place_And_The_Member_Arrives()
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.CaseNames);

        var results = await ReplayedResponses.RoundTripAsync(Files.Value, Script, backend.Http);

        var actual = string.Join("\n", results.Select(r => r.GetRawText()));
        Assert.True(actual == """
            ["/api/cs/r/1",["1:mode"]]
            ["/api/cs/q?v=1&n=2&f=2",["1:mode 2:MODE 2"]]
            ["2:MODE"]
            ["/api/cs/o?V=1&N=2&In.V=1&L=1&L=2&F=6",["1:mode 2:MODE 1:mode [1:mode,2:MODE] 6"]]
            ["/api/cs/d?m%5B0%5D.Key=1&m%5B0%5D.Value=2",["1:mode=2:MODE"]]
            ["1:mode 2:MODE 1:mode [2:MODE] 2"]
            ["1:mode=2:MODE"]
            ["/api/cs/a/mode",["0:Mode"]]
            """, actual);
    }
}
