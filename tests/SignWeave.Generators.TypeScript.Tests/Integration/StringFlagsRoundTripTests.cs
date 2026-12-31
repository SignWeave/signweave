using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #236 for the TypeScript family: a <c>[Flags]</c> enum under a string converter is what the
/// serializer writes, the names of the members that are set joined by ", ", or the number of a
/// value no names stand for: <c>string | number</c>, not the union of the single names. A path
/// and a query value is written by the C# names, each looked up. The backend is
/// <see cref="HubBackends.StringFlags"/>; what the framework does is pinned by the test of the same
/// name in the .NET generator's tests.
/// </summary>
public sealed class StringFlagsRoundTripTests
{
    private static readonly Lazy<IReadOnlyList<EmittedFile>> Files = new(() => RecordedRequests.Generate(InlineBackend.Compile(HubBackends.StringFlags)));

    [Fact]
    public void A_Flags_Enum_Is_A_String_Or_A_Number_With_Its_Names_In_The_Doc_Comment()
    {
        var schema = Files.Value.Single(f => f.RelativePath == "schema.ts").Contents;

        Assert.Contains(
            "/** Flags: the names of the members that are set, joined by \", \", or the number of a value no names stand for. The names: \"read\", \"may-write\", \"runAll\". */\n"
            + "export type Access = string | number;\n",
            schema,
            StringComparison.Ordinal);
    }

    [Fact]
    public void A_Flags_Enum_At_A_Property_With_A_Converter_Of_Its_Own_Is_What_That_Converter_Writes()
    {
        const string Source = """
            using System.Text.Json.Serialization;
            using Microsoft.AspNetCore.Mvc;

            namespace Backend;

            [Flags] public enum Marks { Read = 1, Starred = 2 }

            [Flags, JsonConverter(typeof(JsonStringEnumConverter))] public enum Tags { Red = 1, Blue = 2 }

            public record Note([property: JsonConverter(typeof(JsonStringEnumConverter))] Marks Named, [property: JsonConverter(typeof(JsonNumberEnumConverter<Tags>))] Tags Numbered, Marks Plain);

            [ApiController, Route("api/notes")]
            public class NotesController : ControllerBase
            {
                [HttpPost] public Note Echo(Note note) => note;
            }
            """;
        var schema = RecordedRequests.Generate(InlineBackend.Compile(Source)).Single(f => f.RelativePath == "schema.ts").Contents;

        Assert.Contains("export interface Note {\n    Named: string | number;\n    Numbered: number;\n    Plain: Marks;\n}\n", schema, StringComparison.Ordinal);
        Assert.Contains("export type Tags = string | number;\n", schema, StringComparison.Ordinal);
        Assert.Contains("export type Marks = number;\n", schema, StringComparison.Ordinal);
    }

    private const string Script = """
        import { createGrantsClient } from "./rest-client";
        import { adapter } from "./recorder";
        import { ok } from "./runtime/http-adapter";
        import type { Access } from "./schema";

        async function main(): Promise<void> {
            const grants = createGrantsClient(adapter);
            const all: Access = "read, may-write, runAll";
            console.log("RESULT " + JSON.stringify(await ok(grants.echo({ access: all, maybe: null }))));
            console.log("RESULT " + JSON.stringify(await ok(grants.echo({ access: 3, maybe: 8 }))));
            console.log("RESULT " + JSON.stringify(await ok(grants.odd())));
            console.log("RESULT " + JSON.stringify(await ok(grants.byPath("read, may-write"))));
            console.log("RESULT " + JSON.stringify(await ok(grants.byQuery({ access: "runAll,may-write" }))));
            console.log("RESULT " + JSON.stringify(await ok(grants.byQuery({ access: 5 }))));
        }

        void main();
        """;

    [TypeScriptFact]
    public async Task The_Client_Sends_And_Reads_What_The_Backend_Writes_And_Reads()
    {
        await using var backend = await InlineBackend.HostAsync(HubBackends.StringFlags);
        // The script without its output: only the requests.
        var requests = RecordedRequests.Record(Files.Value, System.Text.RegularExpressions.Regex.Replace(Script, @"console\.log\(""RESULT "" \+ JSON\.stringify\((.*)\)\);", "void ($1);"));

        var results = await ReplayedResponses.RoundTripAsync(Files.Value, Script, backend.Http);

        Assert.Equal(
            [
                "POST /api/grants",
                "POST /api/grants",
                "GET /api/grants/odd",
                "GET /api/grants/Read%2C%20Write",
                "GET /api/grants?access=RunAll%2C+Write",
                "GET /api/grants?access=5",
            ],
            requests.Select(r => $"{r.Method} {r.Url}"));
        Assert.Equal(
            [
                """{"access":"read, may-write, runAll","maybe":null}""",
                """{"access":"read, may-write","maybe":8}""",
                """{"access":9,"maybe":0}""",
                """["Read, Write"]""",
                """["Write, RunAll"]""",
                """["Read, RunAll"]""",
            ],
            results.Select(r => r.GetRawText()));
    }

    [TypeScriptFact]
    public async Task The_Hub_Client_Receives_And_Sends_What_The_Hub_Writes_And_Reads()
    {
        var lines = await HubRoundTrip.RunAsync(
            HubBackends.StringFlags,
            """import { createGrantsHubClient } from "./hub-client";""",
            """
            const connection = connect("/hubs/grants");
            const hub = createGrantsHubClient(connection);
            const granted = new Promise<string>(resolve => hub.onGranted(grant => resolve(JSON.stringify(grant))));
            await connection.start();
            await hub.announce();
            print(await granted);
            print(JSON.stringify(await hub.echo({ access: "runAll, read", maybe: 9 })));
            """);

        Assert.Equal(["""{"access":"read, runAll","maybe":8}""", """{"access":"read, runAll","maybe":9}"""], lines);
    }
}
