using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #406: every arm carries the operation it came from, and an <c>ApiError</c> reads it from its arm.
/// Two controllers of a backend hosted on a local port answer the same statuses, so nothing but the
/// operation tells their errors apart: a declared 409, a status nothing declares (the catch-all
/// arm) and a 403 that <c>onResponse</c> marks as handled, each through <c>ok()</c> and
/// <c>expectStatus()</c>. The generated client runs in Node with the shipped adapter. The member is
/// not enumerable, so an arm and an error print, serialize and compare as before; an arm and an
/// error written by hand have none, and neither has a network error or an abort.
/// </summary>
public sealed class ResponseOperationRoundTripTests
{
    private const string Backend = """
        using Microsoft.AspNetCore.Mvc;

        namespace Harbor;

        public sealed record Tide(int id, string name);

        [ApiController, Route("tides")]
        public sealed class TidesController : ControllerBase
        {
            [HttpGet("{id:int}")]
            [ProducesResponseType(typeof(ProblemDetails), 409)]
            [ProducesResponseType(typeof(ProblemDetails), 403)]
            public ActionResult<Tide> Get(int id) => id == 200 ? new Tide(1, "high") : StatusCode(id, new ProblemDetails { Title = "No" });

            [HttpDelete("{id:int}")]
            [ProducesResponseType(204)]
            [ProducesResponseType(typeof(ProblemDetails), 409)]
            [ProducesResponseType(typeof(ProblemDetails), 403)]
            public IActionResult Delete(int id) => id == 204 ? NoContent() : StatusCode(id, new ProblemDetails { Title = "No" });
        }

        [ApiController, Route("beacons")]
        public sealed class BeaconsController : ControllerBase
        {
            [HttpGet("{id:int}")]
            [ProducesResponseType(typeof(ProblemDetails), 409)]
            [ProducesResponseType(typeof(ProblemDetails), 403)]
            public ActionResult<Tide> Get(int id) => id == 200 ? new Tide(2, "north") : StatusCode(id, new ProblemDetails { Title = "No" });
        }
        """;

    private const string Script = """
        import { createBackendClient, expectStatus, isHandled, ok, ApiError, type HttpOperation, type ResponseOf } from "./client";

        function print(...values: unknown[]): void {
            console.log(values.map(v => typeof v === "string" ? v : JSON.stringify(v)).join(" "));
        }

        const thrown = (call: Promise<unknown>): Promise<unknown> => call.then(() => undefined, (e: unknown) => e);
        const name = (operation: HttpOperation | undefined): string => (operation ? `${operation.controller}.${operation.action}` : "none");

        async function main(): Promise<void> {
            const client = createBackendClient({
                baseUrl: url,
                onResponse: ({ response }) => (response.status === 403 ? "handled" : undefined),
            });
            const { tides, beacons } = client.rest;

            // The same status from three operations: a declared arm, one marked as handled, the catch-all arm.
            for (const status of [409, 403, 418]) {
                for (const call of [() => tides.get(status), () => tides.delete(status), () => beacons.get(status)]) {
                    const error = await thrown(ok<Awaited<ReturnType<typeof tides.get>>>(call() as ReturnType<typeof tides.get>));
                    if (error instanceof ApiError)
                        print("ok", error.status, name(error.operation), isHandled(error), error.response.unexpected === true, error.operation === error.response.operation, error.message);
                }
                const error = await thrown(expectStatus(beacons.get(status), 200));
                if (error instanceof ApiError) print("expectStatus", error.status, name(error.operation));
            }

            // A success has it too, and an error expectStatus throws for one.
            const found = await tides.get(200);
            const gone = await tides.delete(204);
            print("success", name(found.operation), name(gone.operation), found.operation);
            const refused = await thrown(expectStatus(tides.get(200), 409));
            print("refused", refused instanceof ApiError && name(refused.operation));

            // Not enumerable: keys, a spread copy, JSON and structuredClone leave it out; destructuring reads it.
            const { operation } = found;
            print("arm", Object.keys(found), found, "operation" in { ...found }, structuredClone({ ...found }), name(operation));
            const conflict = await thrown(ok(tides.get(409)));
            print("error", Object.keys(conflict as object), conflict, Object.prototype.hasOwnProperty.call(conflict, "operation"));

            // An arm and an error written by hand need none and give undefined.
            const fake: ResponseOf<typeof tides.get> = { status: 200, body: { id: 7, name: "low" } };
            const byHand: ApiError = Object.assign(new Error("HTTP 500"), { status: 500, response: { status: 500 } });
            print("by hand", fake.operation === undefined, new ApiError(fake).operation === undefined, byHand.operation === undefined);

            // No response, no arm: a network error and an abort are what fetch throws, without an operation.
            const offline = await thrown(createBackendClient({ baseUrl: "http://127.0.0.1:1" }).rest.tides.get(200));
            const aborted = await thrown(tides.get(200, { signal: AbortSignal.abort() }));
            for (const error of [offline, aborted]) print("no response", error instanceof ApiError, "operation" in (error as object));
        }

        main().catch((e: unknown) => print("failed:", e instanceof Error ? e.message : e));
        """;

    [TypeScriptFact(Timeout = 60_000)]
    public async Task Every_Arm_And_Its_ApiError_Say_Which_Operation_They_Came_From()
    {
        var files = RecordedRequests.Generate(InlineBackend.Compile(Backend));
        await using var backend = await InlineBackend.HostAsync(Backend, listen: true);
        var script = $"const url = \"{backend.BaseUrl}\";\n" + Script;
        // The backend answers on thread-pool threads while Node runs.
        var output = await Task.Run(() => TypeScriptCheck.Run([.. files.Select(f => (f.RelativePath, f.Contents)), ("main.ts", script)], "main.ts"));
        var lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        Assert.Equal(
            [
                // A declared arm: the message is what it was.
                "ok 409 tides.get false false true HTTP 409",
                "ok 409 tides.delete false false true HTTP 409",
                "ok 409 beacons.get false false true HTTP 409",
                "expectStatus 409 beacons.get",
                // Marked as handled: the arm is a copy, which has the operation as well.
                "ok 403 tides.get true false true HTTP 403",
                "ok 403 tides.delete true false true HTTP 403",
                "ok 403 beacons.get true false true HTTP 403",
                "expectStatus 403 beacons.get",
                // The catch-all arm.
                "ok 418 tides.get false true true HTTP 418",
                "ok 418 tides.delete false true true HTTP 418",
                "ok 418 beacons.get false true true HTTP 418",
                "expectStatus 418 beacons.get",
                """success tides.get tides.delete {"controller":"tides","action":"get","anonymous":true}""",
                "refused tides.get",
                """arm ["status","body"] {"status":200,"body":{"id":1,"name":"high"}} false {"status":200,"body":{"id":1,"name":"high"}} tides.get""",
                """error ["status","response","name"] {"status":409,"response":{"status":409,"body":{"title":"No","status":409}},"name":"ApiError"} false""",
                "by hand true true true",
                "no response false false",
                "no response false false",
            ],
            lines);
    }
}
