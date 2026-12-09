using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #369: a backend that answers a 409 ProblemDetails with a code of its own when the context of
/// the session has changed, a 403, and a 401 for an operation under [Authorize], hosted on a local
/// port. The generated TypeScript client runs in Node with the shipped adapter, through the entry
/// point; its onResponse reads the code from a clone and marks what it handles. The caller gets
/// its arms, the 409's typed body included, and ok() throws an ApiError that says so.
/// </summary>
public sealed class ResponseHookRoundTripTests
{
    private const string Backend = """
        using Microsoft.AspNetCore.Authorization;
        using Microsoft.AspNetCore.Builder;
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Mvc;

        namespace Harbor;

        public sealed record Beacon(int Id, string Name);

        public static class Startup
        {
            public static void Map(WebApplication app)
            {
                // A stand-in for authentication: [Authorize] endpoints answer 401 without the header.
                app.UseRouting();
                app.Use(async (context, next) =>
                {
                    var endpoint = context.GetEndpoint();
                    var open = endpoint?.Metadata.GetMetadata<IAllowAnonymous>() is not null;
                    if (!open && endpoint?.Metadata.GetMetadata<IAuthorizeData>() is not null && !context.Request.Headers.ContainsKey("X-Signed-In"))
                    {
                        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                        return;
                    }
                    await next(context);
                });
            }
        }

        [ApiController, Route("beacons")]
        public sealed class BeaconsController : ControllerBase
        {
            [HttpGet("{id:int}")]
            [ProducesResponseType(typeof(ProblemDetails), 409)]
            [ProducesResponseType(typeof(ProblemDetails), 403)]
            public ActionResult<Beacon> Get(int id) => id switch
            {
                1 => new Beacon(1, "north"),
                2 => Conflict(new ProblemDetails { Title = "Changed", Extensions = { ["code"] = "session-context-changed" } }),
                3 => Conflict(new ProblemDetails { Title = "Taken", Extensions = { ["code"] = "name-taken" } }),
                _ => StatusCode(403, new ProblemDetails { Title = "Forbidden" }),
            };

            [HttpGet("secret"), Authorize]
            public ActionResult<Beacon> Secret() => new Beacon(9, "secret");
        }
        """;

    private const string Script = """
        import { createBackendClient, isHandled, ok, ApiError } from "./client";

        function print(...values: unknown[]): void {
            console.log(values.map(v => typeof v === "string" ? v : JSON.stringify(v)).join(" "));
        }

        async function main(): Promise<void> {
            const seen: string[] = [];
            let reloads = 0;
            const client = createBackendClient({
                baseUrl: url,
                onResponse: async ({ response, operation }) => {
                    seen.push(`${operation.action} ${response.status}`);
                    if (response.status === 409) {
                        const problem = JSON.parse(await response.clone().text()) as { code?: string };
                        if (problem.code !== "session-context-changed") return;
                        reloads++;
                        return "handled";
                    }
                    if (response.status === 403) return "handled";
                },
                onUnauthorized: () => "handled",
            });
            const beacons = client.rest.beacons;

            print("200", await beacons.get(1));
            print("409", await beacons.get(2));
            print("409 other", await beacons.get(3));
            print("403", await beacons.get(4));
            print("401", await beacons.secret());

            const error = await ok(beacons.get(2)).then(() => undefined, (e: unknown) => e);
            print("ok", error instanceof ApiError, isHandled(error), error instanceof ApiError ? error.status : null);
            print("seen", seen, reloads);
        }

        main().catch((e: unknown) => print("failed:", e instanceof Error ? e.message : e));
        """;

    [TypeScriptFact(Timeout = 60_000)]
    public async Task OnResponse_Marks_The_Answers_It_Handles_And_The_Caller_Keeps_Their_Arms()
    {
        var files = RecordedRequests.Generate(InlineBackend.Compile(Backend));
        await using var backend = await InlineBackend.HostAsync(Backend, listen: true);
        var script = $"const url = \"{backend.BaseUrl}\";\n" + Script;
        // The backend answers on thread-pool threads while Node runs.
        var output = await Task.Run(() => TypeScriptCheck.Run([.. files.Select(f => (f.RelativePath, f.Contents)), ("main.ts", script)], "main.ts"));
        var lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        Assert.Equal(
            [
                """200 {"status":200,"body":{"id":1,"name":"north"}}""",
                // The typed ProblemDetails is still in the arm, with handled: true.
                """409 {"status":409,"body":{"title":"Changed","status":409,"code":"session-context-changed"},"handled":true}""",
                """409 other {"status":409,"body":{"title":"Taken","status":409,"code":"name-taken"}}""",
                """403 {"status":403,"body":{"title":"Forbidden","status":403},"handled":true}""",
                // onUnauthorized marked it; onResponse sees it after that.
                """401 {"status":401,"handled":true}""",
                "ok true true 409",
                """seen ["get 200","get 409","get 409","get 403","secret 401","get 409"] 2""",
            ],
            lines);
    }
}
