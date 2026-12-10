using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #390: every arm carries the headers of its response. A backend hosted on a local port sets a
/// header of its own on a 200 with a body, a 204, a declared 409 that onResponse marks as handled,
/// a status nothing declares (the catch-all arm), a file, a 401 that onUnauthorized marks as
/// handled, and a 401 that onUnauthorized repeats, whose arm has the headers of the repetition. The generated TypeScript client runs in Node
/// with the shipped adapter, through the entry point, and reads the header from each arm and from
/// the ApiError of ok(). The member is not enumerable, so an arm prints and compares as before, and
/// an arm and an error written by hand still compile.
/// </summary>
public sealed class ResponseHeadersRoundTripTests
{
    private const string Backend = """
        using Microsoft.AspNetCore.Authorization;
        using Microsoft.AspNetCore.Builder;
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Mvc;

        namespace Harbor;

        public sealed record Tide(int id, string name);

        public static class Startup
        {
            public static void Map(WebApplication app)
            {
                // A stand-in for authentication: [Authorize] endpoints answer 401 without the header.
                app.UseRouting();
                app.Use(async (context, next) =>
                {
                    var endpoint = context.GetEndpoint();
                    if (endpoint?.Metadata.GetMetadata<IAuthorizeData>() is not null && !context.Request.Headers.ContainsKey("X-Signed-In"))
                    {
                        context.Response.Headers["X-Tide"] = "low";
                        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                        return;
                    }
                    // What the authorization middleware marks, so the endpoint runs without it.
                    context.Items["__AuthorizationMiddlewareWithEndpointInvoked"] = true;
                    await next(context);
                });
            }
        }

        [ApiController, Route("tides")]
        public sealed class TidesController : ControllerBase
        {
            [HttpGet("{id:int}")]
            [ProducesResponseType(typeof(ProblemDetails), 409)]
            public ActionResult<Tide> Get(int id)
            {
                Response.Headers["X-Tide"] = "get-" + id;
                return id switch
                {
                    1 => new Tide(1, "high"),
                    2 => Conflict(new ProblemDetails { Title = "Taken" }),
                    _ => StatusCode(418, "teapot"),
                };
            }

            [HttpDelete("{id:int}")]
            public NoContentResult Delete(int id)
            {
                Response.Headers["X-Tide"] = "delete-" + id;
                return NoContent();
            }

            [HttpGet("{id:int}/chart")]
            public FileContentResult Chart(int id)
            {
                Response.Headers["X-Tide"] = "chart-" + id;
                return File(new byte[] { 1, 2, 3 }, "image/png", "chart.png");
            }

            [HttpGet("secret"), Authorize]
            public ActionResult<Tide> Secret() => new Tide(8, "secret");

            [HttpGet("guarded"), Authorize]
            public ActionResult<Tide> Guarded()
            {
                Response.Headers["X-Tide"] = "high";
                return new Tide(9, "guarded");
            }
        }
        """;

    private const string Script = """
        import { createBackendClient, ok, ApiError, type ResponseOf } from "./client";
        import { isFileResponse } from "./runtime/http-adapter";

        function print(...values: unknown[]): void {
            console.log(values.map(v => typeof v === "string" ? v : JSON.stringify(v)).join(" "));
        }

        async function main(): Promise<void> {
            let signedIn = false;
            const client = createBackendClient({
                baseUrl: url,
                headers: () => (signedIn ? { "X-Signed-In": "1" } : {}),
                // secret: marked as handled; guarded: signed in, and sent once more.
                onUnauthorized: ({ operation }) => {
                    if (operation.action === "secret") return "handled";
                    signedIn = true;
                    return true;
                },
                onResponse: ({ response }) => (response.status === 409 ? "handled" : undefined),
            });
            const tides = client.rest.tides;

            const found = await tides.get(1);
            print("200", found.headers?.get("X-Tide") ?? "none", typeof found.headers?.get("Date"), found);
            const gone = await tides.delete(1);
            print("204", gone.status, gone.headers?.get("X-Tide") ?? "none", gone);
            const taken = await tides.get(2);
            print("409", taken.handled === true, taken.headers?.get("X-Tide") ?? "none");
            const teapot = await tides.get(3);
            print("418", teapot.unexpected === true, teapot.headers?.get("X-Tide") ?? "none");
            const chart = await tides.chart(1);
            print("file", chart.status === 200 && !chart.unexpected && isFileResponse(chart.body), chart.headers?.get("X-Tide") ?? "none");
            const secret = await tides.secret();
            print("401", secret.status, secret.handled === true, secret.headers?.get("X-Tide") ?? "none");
            const guarded = await tides.guarded();
            print("repeated", guarded.status, guarded.headers?.get("X-Tide") ?? "none");

            // Not enumerable: keys, a spread copy and JSON leave it out; destructuring reads it.
            const { headers } = found;
            print("keys", Object.keys(found), "spread" + ("headers" in { ...found } ? " has headers" : " has none"), headers === found.headers);

            const error = await ok(tides.get(3)).then(() => undefined, (e: unknown) => e);
            print("ok", error instanceof ApiError && error.headers?.get("X-Tide"), error instanceof ApiError && error.headers === error.response.headers);

            // Code that takes a result apart, and arms and errors written by hand, compile as before.
            switch (found.status) {
                case 200:
                    if (!found.unexpected) print("switch", found.body.name);
                    break;
                default:
                    break;
            }
            const fake: ResponseOf<typeof tides.get> = { status: 200, body: { id: 7, name: "low" } };
            const fakeError = new ApiError(fake);
            print("by hand", fake.headers === undefined, fakeError.headers === undefined, fakeError.status);
        }

        main().catch((e: unknown) => print("failed:", e instanceof Error ? e.message : e));
        """;

    [TypeScriptFact(Timeout = 60_000)]
    public async Task Every_Arm_Carries_The_Headers_Of_Its_Response()
    {
        var files = RecordedRequests.Generate(InlineBackend.Compile(Backend));
        await using var backend = await InlineBackend.HostAsync(Backend, listen: true);
        var script = $"const url = \"{backend.BaseUrl}\";\n" + Script;
        // The backend answers on thread-pool threads while Node runs.
        var output = await Task.Run(() => TypeScriptCheck.Run([.. files.Select(f => (f.RelativePath, f.Contents)), ("main.ts", script)], "main.ts"));
        var lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        Assert.Equal(
            [
                // The arm prints as before: headers is not enumerable. Kestrel's Date header is there too.
                """200 get-1 string {"status":200,"body":{"id":1,"name":"high"}}""",
                // An arm without a body.
                """204 204 delete-1 {"status":204}""",
                // An arm onResponse marked as handled.
                "409 true get-2",
                // The catch-all arm.
                "418 true get-3",
                // A file arm.
                "file true chart-1",
                // A 401 that onUnauthorized marked as handled.
                "401 401 true low",
                // A 401 (X-Tide: low) that onUnauthorized repeats: the arm is the repetition's 200, with its headers.
                "repeated 200 high",
                """keys ["status","body"] spread has none true""",
                // The ApiError of ok() has the headers of its arm.
                "ok get-3 true",
                "switch high",
                "by hand true true 200",
            ],
            lines);
    }
}
