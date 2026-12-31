using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #73: the generated TypeScript client for <see cref="InlineBackends.Pitfalls"/>:
/// <c>[BindRequired]</c> in a query, <c>[JsonExtensionData]</c> on a type of the backend's own,
/// and a polymorphic hub payload. What the framework does is pinned by the test of the same
/// name in the .NET generator's tests.
/// </summary>
public sealed class PitfallFixtureRoundTripTests
{
    private static readonly Lazy<IReadOnlyList<EmittedFile>> Files = new(() => RecordedRequests.Generate(InlineBackend.Compile(InlineBackends.Pitfalls)));

    private const string Script = """
        import { createPitClient } from "./rest-client";
        import { adapter } from "./recorder";

        async function main(): Promise<void> {
            const pit = createPitClient(adapter);
            await pit.need({ term: "a", page: 2 });
            await pit.paged({ page: 3 });
            await pit.doc({ title: "t", colour: "red", n: 1 });
        }

        void main();
        """;

    [TypeScriptFact]
    public async Task The_Client_Sends_What_The_Backend_Reads()
    {
        var requests = RecordedRequests.Record(Files.Value, Script);
        await using var backend = await InlineBackend.HostAsync(InlineBackends.Pitfalls);

        var answers = new List<string>();
        foreach (var request in requests)
            answers.Add($"{request.Method} {request.Url} {request.Body} → {await backend.SendAsync(request.Method, request.Url, request.Body)}");

        Assert.Equal(
            [
                "GET /api/pit/need?term=a&page=2  → 200 [\"Need a 2\"]",
                "GET /api/pit/paged?Page=3  → 200 [\"Paged 3 10\"]",
                // Keys the type has no member for are part of the type, and come back.
                """POST /api/pit/doc {"title":"t","colour":"red","n":1} → 200 {"title":"t","colour":"red","n":1}""",
            ],
            answers);
    }

    /// <summary>A polymorphic payload of a hub method and of a hub event is the discriminated union.</summary>
    [TypeScriptFact]
    public void A_Hub_Payload_Is_The_Discriminated_Union()
    {
        const string Consumer = """
            import type { HubConnection } from "@microsoft/signalr";
            import { createDrawingHubClient } from "./hub-client";
            import type { Shape } from "./schema";

            export async function draw(connection: HubConnection): Promise<number> {
                const hub = createDrawingHubClient(connection);
                hub.onDrawn((shape) => {
                    // The discriminator narrows the event's payload.
                    const size: number = shape.kind === "circle" ? shape.radius : shape.side;
                    void size;
                });
                const circle: Shape = { kind: "circle", name: "c", radius: 1.5 };
                const answer = await hub.draw(circle);
                // @ts-expect-error A square has no radius.
                void (answer.kind === "square" && answer.radius);
                return answer.kind === "circle" ? answer.radius : answer.side;
            }
            """;

        TypeScriptCheck.AssertTypeChecks([.. Files.Value.Select(f => (f.RelativePath, f.Contents)), ("consumer.ts", Consumer)]);
    }
}
