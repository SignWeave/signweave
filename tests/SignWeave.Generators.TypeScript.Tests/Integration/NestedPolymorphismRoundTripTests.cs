using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #67: a polymorphic hierarchy whose variant is polymorphic itself. What System.Text.Json writes
/// is pinned by <c>NestedPolymorphismPremiseTests</c> in the .NET generator's tests: each declared
/// type writes its own discriminator, a variant is written with its own fields only, and a value
/// of a base that is not abstract has no discriminator. The union narrows on that: the script is
/// type-checked against the generated types before it runs against a hosted hub.
/// </summary>
public sealed class NestedPolymorphismRoundTripTests
{
    private static string Generated(string path)
        => RecordedRequests.Generate(InlineBackend.Compile(HubBackends.NestedPolymorphism)).Single(f => f.RelativePath == path).Contents.Replace("\r\n", "\n", StringComparison.Ordinal);

    [Fact]
    public void Each_Union_Names_The_Shapes_Its_Discriminators_Stand_For()
    {
        var schema = Generated("schema.ts");

        // The variant that is a union itself is its own record shape here, not its union.
        Assert.Contains(
            "export type Base =\n    ({ kind: \"mid\" } & { a: number; m: number })\n    | ({ kind: \"leaf\" } & Leaf);",
            schema, StringComparison.Ordinal);
        // A Mid as itself has no discriminator.
        Assert.Contains(
            "export type Mid =\n    ({ sub: \"leaf\" } & Leaf)\n    | ({ sub?: undefined } & { a: number; m: number });",
            schema, StringComparison.Ordinal);
        // The fields of the whole chain.
        Assert.Contains("export interface Leaf {\n    a: number;\n    m: number;\n    l: number;\n}", schema, StringComparison.Ordinal);
    }

    [Fact]
    public void A_Result_And_An_Event_SignalR_Writes_With_Another_Discriminator_Are_Left_Out()
    {
        var hub = Generated("hub-client.ts");

        Assert.DoesNotContain("top(", hub, StringComparison.Ordinal);
        Assert.DoesNotContain("onPushed", hub, StringComparison.Ordinal);
        Assert.Contains("read(value: Base)", hub, StringComparison.Ordinal);
        Assert.Contains("onHeld(", hub, StringComparison.Ordinal);
    }

    [TypeScriptFact]
    public async Task The_Unions_Narrow_On_What_Is_On_The_Wire()
    {
        var lines = await HubRoundTrip.RunAsync(
            HubBackends.NestedPolymorphism,
            """
            import { createShapesHubClient } from "./hub-client";
            import type { Base, Mid } from "./schema";
            """,
            """
            function describe(b: Base): string {
                switch (b.kind) {
                    case "mid": return `mid ${b.a} ${b.m}`;
                    case "leaf": return `leaf ${b.a} ${b.m} ${b.l}`;
                }
            }
            function describeMid(m: Mid): string {
                return m.sub === "leaf" ? `leaf ${m.a} ${m.m} ${m.l}` : `mid ${m.a} ${m.m}`;
            }

            const connection = connect("/hubs/shapes");
            const hub = createShapesHubClient(connection);
            await connection.start();
            const holder = await hub.get();
            print(describe(holder.item), describeMid(holder.middle), holder.items.map(describe).join(", "));
            const echoed = await hub.echo(holder);
            print(describe(echoed.item), describeMid(echoed.middle), echoed.items.map(describe).join(", "));
            print(await hub.read({ kind: "leaf", a: 1, m: 2, l: 3 }));
            print(await hub.read({ kind: "mid", a: 1, m: 2 }));
            """);

        Assert.Equal(
            [
                "leaf 1 2 3 mid 4 5 mid 6 7, leaf 8 9 10",
                "leaf 1 2 3 mid 4 5 mid 6 7, leaf 8 9 10",
                "Leaf { A = 1, M = 2, L = 3 }",
                "Mid { A = 1, M = 2 }",
            ],
            lines);
    }
}
