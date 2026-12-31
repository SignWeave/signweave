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
            // The status is a number, as its type says: a text would show its quotes.
            const said = standard.filter(m => problem[m] != null).map(m => `${m}=${m === "status" ? JSON.stringify(problem[m]) : String(problem[m])}`);
            said.push(...Object.keys(problem).filter(m => !standard.includes(m)).map(m => `+${m}`));
            const fields = validationErrors && Object.entries(validationErrors).map(([field, messages]) => `${field}=[${messages.join(",")}]`).join(" ");
            return `${said.join(" ")} | ${fields === undefined ? "none" : fields || "empty"}`;
        }
        """;

    /// <summary>Runs <paramref name="main"/> in Node against the hosted backend and returns the lines it prints.</summary>
    /// <param name="main">What the script does with <c>client</c>; the entry point of the client is <c>sw</c>.</param>
    /// <param name="imports">What it imports besides.</param>
    /// <param name="source">The backend.</param>
    /// <param name="clients">The clients of its controllers.</param>
    private static async Task<string[]> RunAsync(string main, string imports = "", string source = ApiProblemBackends.Source, string clients = "answers, berths")
    {
        var files = RecordedRequests.Generate(InlineBackend.Compile(source));
        await using var backend = await InlineBackend.HostAsync(source, listen: true);
        var script = $$"""
            import * as sw from "./client";
            import { print, say, thrown } from "./said";
            {{imports}}

            const baseUrl = "{{backend.BaseUrl}}";
            const { {{clients}} } = sw.createBackendClient({ baseUrl }).rest;

            async function main(): Promise<void> {
                void [{{clients}}, thrown];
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
                        = await (answers[arm] as typeof answers.declared)({ media, text });
                    // ok() throws the error of every arm but the success, whose error is built here.
                    const error = answer.unexpected !== true && answer.status === 200 ? new sw.ApiError(answer) : await thrown(sw.ok(Promise.resolve(answer)));
                    print(`${arm} ${String(media)} ${String(text)} -> ${say(error)}`);
                }
            """);

    private static string Line(string arm, string? media, string? text, string said) => $"{arm} {media ?? "null"} {text ?? "null"} -> {said}";

    [TypeScriptFact(Timeout = 60_000)]
    public async Task An_Error_Has_The_Problem_By_One_Rule_Whatever_Its_Arm()
    {
        var expected = (from arm in ApiProblemBackends.ShowingArms.Concat(ApiProblemBackends.SilentArms) from a in ApiProblemBackends.Answers select (Arm: arm, a.Media, a.Text, a.Said)).ToList();

        var lines = await SayEachAsync(expected.Select(e => (e.Arm, (string?)e.Media, (string?)e.Text)));

        Assert.Equal(expected.Select(e => Line(e.Arm, e.Media, e.Text, e.Said)), lines);
    }

    [TypeScriptFact(Timeout = 60_000)]
    public async Task Without_A_Content_Type_Only_A_Declared_Body_Is_Tried()
    {
        const string Text = """{"title":"Taken"}""";
        var expected = ApiProblemBackends.WithoutContentType;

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
    public async Task A_Backend_That_Writes_Numbers_As_Strings_Has_Problems_With_A_Number()
    {
        var lines = await RunAsync("""
                const calls: Record<string, () => Promise<unknown>> = {
                    empty: () => sw.ok(berths.empty()),
                    own: () => sw.ok(berths.own()),
                    closed: () => sw.ok(berths.closed()),
                    invalid: () => sw.ok(berths.invalid({ name: null })),
                    typedProblem: () => sw.ok(berths.typedProblem()),
                    typedOwn: () => sw.ok(berths.typedOwn()),
                };
                for (const [action, call] of Object.entries(calls)) {
                    const error = await thrown(call());
                    if (error instanceof sw.ApiError) print(action, error.status, error.headers?.get("Content-Type")?.split(";")[0], "->", say(error));
                }
                // The body is what the server sent, as its type says, and the problem a copy with the number: the same one each time.
                const arm = await berths.typedOwn();
                if (arm.unexpected === true || arm.status !== 404) throw new Error("not the declared arm");
                const text: `${number}` | null | undefined = arm.body?.status;
                const error = new sw.ApiError(arm);
                print("body", typeof text, error.problem, error.problem === error.problem, (error.problem as unknown) === arm.body);
            """, source: ApiProblemBackends.TextNumbersSource, clients: "berths");

        Assert.Equal(
            [
                .. ApiProblemBackends.TextNumbers.Select(t => $"{t.Action} {t.Status} {t.Media} -> {t.Said}"),
                """body string {"type":"https://tools.ietf.org/html/rfc9110#section-15.5.5","title":"Gone","status":404} true false""",
            ],
            lines);
    }

    [TypeScriptFact(Timeout = 60_000)]
    public async Task An_Arm_Without_A_Body_Stays_What_It_Was()
    {
        var lines = await RunAsync("""
                const media = "application/problem+json", text = "{\"title\":\"Taken\"}";
                // Declared without a body, and declared as a string: the arm says nothing of the JSON.
                for (const [name, call] of [["bodiless", () => answers.bodiless({ media, text })], ["words", () => answers.words({ media, text })]] as const) {
                    const arm = await call();
                    print(name, arm, Object.keys(arm), "body" in arm, { ...arm }, structuredClone(arm), say(new sw.ApiError(arm)));
                    print(name, "error", new sw.ApiError(arm));
                }
                // Marked as handled, the arm is a copy, and its error has the problem as well.
                const marking = sw.createBackendClient({ baseUrl, onResponse: () => sw.handled });
                const handled = await thrown(sw.ok(marking.rest.answers.bodiless({ media, text })));
                print("handled", sw.isHandled(handled), say(handled), handled);
            """);

        Assert.Equal(
            [
                """bodiless {"status":400} ["status"] false {"status":400} {"status":400} title=Taken | none""",
                """bodiless error {"status":400,"response":{"status":400},"name":"ApiError"}""",
                """words {"status":400} ["status"] false {"status":400} {"status":400} title=Taken | none""",
                """words error {"status":400,"response":{"status":400},"name":"ApiError"}""",
                """handled true title=Taken | none {"status":400,"response":{"status":400,"handled":true},"name":"ApiError"}""",
            ],
            lines);
    }

    [TypeScriptFact(Timeout = 60_000)]
    public async Task Only_The_Json_Of_An_Error_Is_Read_And_Any_Other_Body_Is_Let_Go_Of()
    {
        var lines = await RunAsync("""
                // An adapter that says what the client does with the body.
                async function what(name: string, status: number, contentType: string | null, body: () => Promise<string>, method: "bodiless" | "remove" | "look" = "bodiless"): Promise<void> {
                    const did: string[] = [];
                    const response: HttpResponse = {
                        status,
                        headers: { get: header => (header.toLowerCase() === "content-type" ? contentType : null) },
                        body: { cancel: async () => { did.push("cancelled"); } } as unknown as ReadableStream<Uint8Array>,
                        text: () => { did.push("read"); return body(); },
                        blob: () => Promise.reject(new Error("no blob")),
                        clone: () => { throw new Error("no clone"); },
                    };
                    const arm = await createAnswersClient({ request: async () => response })[method]({ media: null, text: null });
                    print(name, did, arm, say(new sw.ApiError(arm)));
                }

                const problem = async () => "{\"title\":\"Taken\"}";
                await what("json", 400, "application/json", problem);
                await what("no content type", 400, null, problem);
                await what("empty", 400, null, async () => "");
                await what("malformed", 400, "application/json", async () => "{");
                await what("text", 400, "text/plain", problem);
                await what("events", 400, "text/event-stream", problem);
                // The connection breaks, or the call is aborted, after the status: the arm is there all the same.
                await what("broken", 400, "application/json", () => Promise.reject(new TypeError("terminated")));
                // A success without a body, and a HEAD request: nothing is read.
                await what("success", 204, "application/json", problem, "remove");
                await what("head", 400, "application/json", problem, "look");
                // A test double may be a status and nothing else: such an arm needs no more.
                for (const [name, double] of [["status alone", { status: 400 }], ["no headers", { status: 400, text: problem }]] as const) {
                    const arm = await createAnswersClient({ request: async () => double as unknown as HttpResponse }).bodiless({ media: null, text: null });
                    print(name, arm, arm.headers === undefined, say(new sw.ApiError(arm)));
                }
            """, imports: "import { createAnswersClient } from \"./rest-client\"; import type { HttpResponse } from \"./runtime/http-adapter\";");

        Assert.Equal(
            [
                """json ["read"] {"status":400} title=Taken | none""",
                """no content type ["read"] {"status":400} title=Taken | none""",
                """empty ["read"] {"status":400} none""",
                """malformed ["read"] {"status":400} none""",
                """text ["cancelled"] {"status":400} none""",
                """events ["cancelled"] {"status":400} none""",
                """broken ["read"] {"status":400} none""",
                """success ["cancelled"] {"status":204} none""",
                """head ["cancelled"] {"status":400} none""",
                """status alone {"status":400} true none""",
                """no headers {"status":400} true none""",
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
                const unknown: sw.ApiProblem | undefined = new sw.ApiError({ status: 400, body: { title: "x", status: "open" }, headers: new Headers({ "Content-Type": "application/problem+json" }) }).problem;
                print("unknown status", unknown);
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
                """unknown status {"title":"x","status":"open"}""",
                "file none",
            ],
            lines);
    }
}
