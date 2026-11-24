using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #177, ADR 0030: the generated TypeScript client leaves an optional placeholder behind a dot
/// out together with the dot, and a parameter the route needs is a required one. The backend is
/// <see cref="InlineBackends.OptionalPlaceholders"/>; what ASP.NET Core matches is pinned by the
/// test of the same name in the .NET generator's tests.
/// </summary>
public sealed class OptionalPlaceholderRoundTripTests
{
    private static readonly Lazy<IReadOnlyList<EmittedFile>> Files = new(
        () => RecordedRequests.Generate(InlineBackend.Compile(InlineBackends.OptionalPlaceholders)));

    private const string Script = """
        import { createFilesClient } from "./rest-client";
        import { adapter } from "./recorder";

        async function main(): Promise<void> {
            const files = createFilesClient(adapter);
            await files.file("report", "txt");
            await files.file("report");
            await files.file("report", null);
            await files.file("report", "");
            await files.meta("a", "md");
            await files.meta("a");
            await files.parts("a", "b");
            await files.parts("a", "b", "c");
            await files.typed("q", "r");
            await files.mid("a");
            await files.def(3);
            await files.two();
            await files.two("a");
            await files.last();
            await files.last(3);
            await files.int(3);
            await files.fmt(5);
            await files.paged(5);
            await files.sized(5);
            await files.lang();
        }

        void main();
        """;

    [TypeScriptFact]
    public async Task The_Client_Requests_A_Path_The_Route_Matches()
    {
        var requests = RecordedRequests.Record(Files.Value, Script);
        await using var backend = await InlineBackend.HostAsync(InlineBackends.OptionalPlaceholders);

        var answers = new List<string>();
        foreach (var request in requests)
            answers.Add($"{request.Method} {request.Url} → {await backend.SendAsync(request.Method, request.Url, request.Body)}");

        Assert.Equal(
            [
                "GET /o/files/report.txt → 200 [\"File report txt\"]",
                // Without a value the dot is left out with it.
                "GET /o/files/report → 200 [\"File report -\"]",
                "GET /o/files/report → 200 [\"File report -\"]",
                "GET /o/files/report → 200 [\"File report -\"]",
                "GET /o/docs/a.md/meta → 200 [\"Meta a md\"]",
                "GET /o/docs/a/meta → 200 [\"Meta a -\"]",
                "GET /o/parts/a.b → 200 [\"Parts a b -\"]",
                "GET /o/parts/a.b.c → 200 [\"Parts a b c\"]",
                "GET /o/typed/q.r → 200 [\"Typed q r\"]",
                "GET /o/mid/a/tail → 200 [\"Mid a\"]",
                "GET /o/def/3/tail → 200 [\"Def 3\"]",
                "GET /o/two → 200 [\"Two - -\"]",
                "GET /o/two/a → 200 [\"Two a -\"]",
                "GET /o/last → 200 [\"Last 7\"]",
                "GET /o/last/3 → 200 [\"Last 3\"]",
                "GET /o/int/3 → 200 [\"Int 3\"]",
                // A placeholder without a parameter that the route matches without is left out.
                "GET /o/fmt/5 → 200 [\"Fmt 5 -\"]",
                "GET /o/paged/5 → 200 [\"Paged 5 -\"]",
                "GET /o/sized/5 → 200 [\"Sized 5 10\"]",
                // One the route needs is sent as written.
                "GET /o/lang/%7Bculture%7D/hello → 200 [\"Lang {culture}\"]",
            ],
            answers);
    }

    [TypeScriptFact]
    public void A_Call_Without_A_Value_The_Route_Needs_Does_Not_Compile()
    {
        const string Calls = """
            import { createFilesClient } from "./rest-client";
            import { adapter } from "./recorder";

            const files = createFilesClient(adapter);
            // @ts-expect-error: "mid/{x?}/tail" needs the segment.
            void files.mid();
            // @ts-expect-error: "def/{x=1}/tail" needs the segment.
            void files.def();
            // @ts-expect-error: "typed/{name}.{ext=txt}" needs the value behind the dot.
            void files.typed("q");
            // The action admits null, so the type does; the client refuses it when called.
            void files.mid(null);
            """;

        TypeScriptCheck.AssertTypeChecks(
            [.. Files.Value.Select(file => (file.RelativePath, file.Contents)), ("recorder.ts", RecordedRequests.Recorder), ("calls.ts", Calls)]);
    }

    [Fact]
    public void A_Parameter_The_Route_Needs_Is_Required_And_A_Dot_Is_Left_Out_With_Its_Placeholder()
    {
        var client = Files.Value.First(f => f.RelativePath == "rest-client.ts").Contents;

        Assert.Contains("mid(x: string | null, options?: RequestOptions)", client);
        Assert.Contains("def(x: number, options?: RequestOptions)", client);
        Assert.Contains("typed(name: string, ext: string | null, options?: RequestOptions)", client);
        Assert.Contains("file(name: string, ext?: string | null, options?: RequestOptions)", client);
        Assert.Contains("last(x?: number, options?: RequestOptions)", client);

        // Without the placeholder behind its dot the first value is its segment alone, so it is
        // checked like one: it must not be "." or "..".
        Assert.Contains("path: `/o/files/${pathSegment(\"name\", name)}${hasPathValue(ext) ? \".\" + pathPart(\"ext\", ext) : \"\"}`,", client);
        Assert.Contains("path: `/o/docs/${pathSegment(\"name\", name)}${hasPathValue(ext) ? \".\" + pathPart(\"ext\", ext) : \"\"}/meta`,", client);
        Assert.Contains("path: `/o/typed/${pathPart(\"name\", name)}.${pathPart(\"ext\", ext)}`,", client);
        Assert.Contains("path: `/o/mid/${pathSegment(\"x\", x)}/tail`,", client);
    }
}
