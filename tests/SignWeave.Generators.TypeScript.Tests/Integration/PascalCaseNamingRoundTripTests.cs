using SignWeave.Config;
using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #238 for the TypeScript family: with <c>propertyNaming: PascalCase</c> and <c>enumNaming:
/// PascalCase</c> a type has the names the backend's policy writes, a name declared in another
/// case changed (<c>id</c> is <c>Id</c>), as the .NET client now reads and writes them. The
/// backend is <see cref="HubBackends.PascalCase"/>; what it writes is pinned by the test of the
/// same name in the .NET generator's tests.
/// </summary>
public sealed class PascalCaseNamingRoundTripTests
{
    private static readonly SignWeaveConfig Config = ConfigLoader.Parse(
        "serialization:\n  rest:\n    propertyNaming: PascalCase\n    enumNaming: PascalCase\n  signalR:\n    propertyNaming: PascalCase\n    enumNaming: PascalCase\n");

    private static readonly Lazy<IReadOnlyList<EmittedFile>> Files = new(() => RecordedRequests.Generate(InlineBackend.Compile(HubBackends.PascalCase), Config));

    [Fact]
    public void A_Type_Has_The_Names_The_Policy_Writes()
    {
        var schema = Files.Value.Single(f => f.RelativePath == "schema.ts").Contents;

        Assert.Contains("export type Mood = \"Calm\" | \"Busy\";", schema, StringComparison.Ordinal);
        Assert.Contains("export interface Note {\n    Id: string;\n    Title: string;\n    Mood: Mood;\n    Other: Mood;\n}\n", schema, StringComparison.Ordinal);
    }

    [TypeScriptFact]
    public async Task The_Client_Reads_What_It_Sent()
    {
        const string Script = """
            import { createNotesClient } from "./rest-client";
            import { adapter } from "./recorder";
            import { ok } from "./runtime/http-adapter";

            async function main(): Promise<void> {
                const note = await ok(createNotesClient(adapter).echo({ Id: "a", Title: "t", Mood: "Calm", Other: "Busy" }));
                console.log("RESULT " + JSON.stringify(note));
            }

            void main();
            """;
        await using var backend = await InlineBackend.HostAsync(HubBackends.PascalCase);

        var results = await ReplayedResponses.RoundTripAsync(Files.Value, Script, backend.Http);

        Assert.Equal("""{"Id":"a","Title":"t","Mood":"Calm","Other":"Busy"}""", Assert.Single(results).GetRawText());
    }

    [TypeScriptFact]
    public async Task The_Hub_Client_Receives_And_Sends_The_Names_The_Hub_Writes()
    {
        var lines = await HubRoundTrip.RunAsync(
            HubBackends.PascalCase,
            Config,
            """import { createNotesHubClient } from "./hub-client";""",
            """
            const connection = connect("/hubs/notes");
            const hub = createNotesHubClient(connection);
            const noted = new Promise<string>(resolve => hub.onNoted(note => resolve(JSON.stringify(note))));
            await connection.start();
            await hub.announce();
            print(await noted);
            print(JSON.stringify(await hub.echo({ Id: "a", Title: "t", Mood: "Calm", Other: "Busy" })));
            """);

        Assert.Equal(["""{"Id":"n-1","Title":"first","Mood":"Calm","Other":"Busy"}""", """{"Id":"a","Title":"t","Mood":"Calm","Other":"Busy"}"""], lines);
    }
}
