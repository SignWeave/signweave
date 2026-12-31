using System.Text.Json;
using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #404: <c>problem</c> and <c>validationErrors</c> of an <c>ApiError</c>, whatever operation
/// failed. The answers and what a client says of them are those of <see cref="ApiProblemBackends"/>,
/// which the .NET client is held to as well. The backend is hosted on a local port, and the generated
/// client runs in Node with the shipped adapter.
/// </summary>
public sealed class ApiProblemRoundTripTests
{
    /// <summary><c>said.ts</c>: what an error says of its problem and its validation errors, as the .NET test writes it.</summary>
    private const string Said = """
        import { ApiError } from "./client";

        export function print(...values: unknown[]): void {
            console.log(values.map(v => typeof v === "string" ? v : JSON.stringify(v)).join(" "));
        }

        export const thrown = (call: Promise<unknown>): Promise<unknown> => call.then(() => undefined, (e: unknown) => e);

        export function say(error: unknown): string {
            if (!(error instanceof ApiError)) return `not an ApiError: ${String(error)}`;
            const { problem, validationErrors } = error;
            if (problem === undefined) return validationErrors === undefined ? "none" : "errors without a problem";
            const standard = ["type", "title", "status", "detail", "instance"];
            const said = standard.filter(m => problem[m] != null).map(m => `${m}=${String(problem[m])}`);
            said.push(...Object.keys(problem).filter(m => !standard.includes(m)).map(m => `+${m}`));
            const fields = validationErrors && Object.entries(validationErrors).map(([field, messages]) => `${field}=[${messages.join(",")}]`).join(" ");
            return `${said.join(" ")} | ${fields === undefined ? "none" : fields || "empty"}`;
        }
        """;

    /// <summary>Runs <paramref name="main"/> in Node against the hosted backend and returns the lines it prints.</summary>
    /// <param name="main">What the script does with <c>client</c>; the entry point of the client is <c>sw</c>.</param>
    /// <param name="imports">What it imports besides.</param>
    private static async Task<string[]> RunAsync(string main, string imports = "")
    {
        var files = RecordedRequests.Generate(InlineBackend.Compile(ApiProblemBackends.Source));
        await using var backend = await InlineBackend.HostAsync(ApiProblemBackends.Source, listen: true);
        var script = $$"""
            import * as sw from "./client";
            import { print, say, thrown } from "./said";
            {{imports}}

            const { answers, berths } = sw.createBackendClient({ baseUrl: "{{backend.BaseUrl}}" }).rest;

            async function main(): Promise<void> {
                void [answers, berths, thrown];
            {{main}}
            }

            main().catch((e: unknown) => print("failed:", e instanceof Error ? e.stack ?? e.message : e));
            """;
        // The backend answers on thread-pool threads while Node runs.
        var output = await Task.Run(() => TypeScriptCheck.Run([.. files.Select(f => (f.RelativePath, f.Contents)), ("said.ts", Said), ("main.ts", script)], "main.ts"));
        return output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd('\r')).ToArray();
    }

    /// <summary>Asks for each answer in turn, and prints what its error says.</summary>
    private static Task<string[]> SayEachAsync(IEnumerable<(string Arm, string? Media, string? Text)> cases)
        => RunAsync($$"""
                const cases: { arm: keyof typeof answers; media: string | null; text: string | null }[] = {{JsonSerializer.Serialize(cases.Select(c => new { arm = c.Arm, media = c.Media, text = c.Text }))}};
                for (const { arm, media, text } of cases) {
                    const answer: sw.ResponseOf<typeof answers.declared> | sw.ResponseOf<typeof answers.untyped> | sw.ResponseOf<typeof answers.forms> | sw.ResponseOf<typeof answers.words> | sw.ResponseOf<typeof answers.bodiless>
                        = await (answers[arm] as typeof answers.declared)(media, text);
                    // ok() throws the error of every arm but the success, whose error is built here.
                    const error = answer.unexpected !== true && answer.status === 200 ? new sw.ApiError(answer) : await thrown(sw.ok(Promise.resolve(answer)));
                    print(`${arm} ${String(media)} ${String(text)} -> ${say(error)}`);
                }
            """);

    private static string Line(string arm, string? media, string? text, string said) => $"{arm} {media ?? "null"} {text ?? "null"} -> {said}";

    [TypeScriptFact(Timeout = 60_000)]
    public async Task An_Error_Has_The_Problem_By_One_Rule_Whatever_Its_Arm()
    {
        var expected = (from arm in ApiProblemBackends.ShowingArms from a in ApiProblemBackends.Answers select (Arm: arm, a.Media, a.Text, a.Said)).ToList();

        var lines = await SayEachAsync(expected.Select(e => (e.Arm, (string?)e.Media, (string?)e.Text)));

        Assert.Equal(expected.Select(e => Line(e.Arm, e.Media, e.Text, e.Said)), lines);
    }

    [TypeScriptFact(Timeout = 60_000)]
    public async Task Without_A_Content_Type_Only_A_Declared_Body_Is_Tried()
    {
        const string Text = """{"title":"Taken"}""";
        var expected = ApiProblemBackends.WithoutContentType.Where(c => c.Arm is "declared" or "undeclared" or "untyped" or "words").ToList();

        var lines = await SayEachAsync(expected.Select(e => (e.Arm, (string?)null, (string?)Text)));

        Assert.Equal(expected.Select(e => Line(e.Arm, null, Text, e.Said)), lines);
    }

    [TypeScriptFact(Timeout = 60_000)]
    public async Task A_Success_Has_No_Problem_And_A_2xx_Nobody_Declares_Only_By_Its_Media_Type()
    {
        const string Text = """{"id":1,"title":"North"}""";

        var lines = await SayEachAsync(ApiProblemBackends.Successes.Select(s => (s.Arm, (string?)s.Media, (string?)Text)));

        Assert.Equal(ApiProblemBackends.Successes.Select(s => Line(s.Arm, s.Media, Text, s.Said)), lines);
    }

    [TypeScriptFact(Timeout = 60_000)]
    public async Task The_Problems_Of_The_Framework_Arrive_Through_Both_Helpers()
    {
        var lines = await RunAsync("""
                for (const action of ["refused", "taken", "takenTyped", "closed"] as const) {
                    const error = await thrown(sw.ok<sw.ResponseOf<typeof berths.closed>>(berths[action]() as ReturnType<typeof berths.closed>));
                    print(action, error instanceof sw.ApiError && error.status, "->", say(error));
                }
                // expectStatus() throws the same error, and the typed arm is what it was.
                const error = await thrown(sw.expectStatus(berths.taken(), 200));
                print("expectStatus", say(error));
                const arm = await berths.taken();
                print("arm", arm);
                // The problem is the body itself, no copy; the errors are the member itself where nothing is left out.
                const refused = await thrown(sw.ok(berths.refused()));
                if (refused instanceof sw.ApiError && refused.response.unexpected !== true)
                    print("same", refused.problem === refused.response.body, refused.validationErrors === refused.problem?.errors);
                // Read from the arm, no member of the error: it prints and compares as before.
                print("error", Object.keys(error as object), error);
            """);

        Assert.Equal(
            [
                .. ApiProblemBackends.Framework.Select(f => $"{f.Action} {f.Status} -> {f.Said}"),
                "expectStatus " + ApiProblemBackends.Framework[1].Said,
                """arm {"status":409,"body":{"type":"https://harbor.test/taken","title":"Taken","status":409,"detail":"The berth is taken.","code":"berth-taken"}}""",
                "same true true",
                """error ["status","response","name"] {"status":409,"response":{"status":409,"body":{"type":"https://harbor.test/taken","title":"Taken","status":409,"detail":"The berth is taken.","code":"berth-taken"}},"name":"ApiError"}""",
            ],
            lines);
    }

    [TypeScriptFact(Timeout = 60_000)]
    public async Task An_Arm_Built_In_Code_Has_The_Problem_Of_Its_Body()
    {
        var lines = await RunAsync("""
                // A test double: a declared arm with a typed body, and the catch-all arm with its JSON.
                const taken: sw.ResponseOf<typeof berths.taken> = { status: 409, body: { type: null, title: "Taken", status: 409, detail: null, instance: null } };
                print("declared", say(new sw.ApiError(taken)));
                const refused: sw.ResponseOf<typeof berths.refused> = { status: 400, body: { type: null, title: "Refused", status: 400, detail: null, instance: null, errors: { Name: ["too short"] } } };
                print("validation", say(new sw.ApiError(refused)));
                print("catch-all", say(new sw.ApiError({ status: 503, body: "", json: { title: "Closed" }, unexpected: true })));
                // The text alone is no JSON: the client sets json where the response says it is.
                print("text", say(new sw.ApiError({ status: 503, body: "{\"title\":\"Closed\"}", unexpected: true })));
                print("no body", say(new sw.ApiError({ status: 409 })), say(new sw.ApiError({ status: 409, body: "Taken" })));
                print("success", say(new sw.ApiError({ status: 200, body: { id: 1, title: "North" } })));
                // An error written by hand needs neither member.
                const byHand: sw.ApiError = Object.assign(new Error("HTTP 409"), { status: 409, response: taken });
                print("by hand", byHand.problem === undefined, byHand.validationErrors === undefined);

                // With the media type of a problem the server's word counts: a member of another type stays as it was sent.
                const strange: sw.ApiProblem | undefined = new sw.ApiError({ status: 400, body: { title: 5, detail: "x" }, headers: new Headers({ "Content-Type": "application/problem+json" }) }).problem;
                print("strange", strange);
                // A file is no problem, whatever its content type says.
                const response: HttpResponse = new Response("{}", { status: 409, headers: { "Content-Type": "application/problem+json" } });
                print("file", say(new sw.ApiError({ status: 409, body: fileResponse(response), headers: response.headers })));
            """, imports: "import { fileResponse, type HttpResponse } from \"./runtime/http-adapter\";");

        Assert.Equal(
            [
                "declared title=Taken status=409 | none",
                "validation title=Refused status=400 +errors | Name=[too short]",
                "catch-all title=Closed | none",
                "text none",
                "no body none none",
                "success none",
                "by hand true true",
                """strange {"title":5,"detail":"x"}""",
                "file none",
            ],
            lines);
    }
}
