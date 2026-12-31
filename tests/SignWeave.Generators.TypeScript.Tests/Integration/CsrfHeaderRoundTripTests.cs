using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #357: a backend that refuses a writing request (POST, PUT, PATCH, DELETE) without a CSRF
/// header and takes a reading one without it, hosted on a local port. The generated TypeScript
/// client runs in Node with the shipped adapter, whose headers function gets the request and sends
/// the header with the writing methods only: through the entry point and through
/// createHttpAdapter, for a JSON body and a form upload alike.
/// </summary>
public sealed class CsrfHeaderRoundTripTests
{
    private const string Backend = """
        using Microsoft.AspNetCore.Builder;
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Mvc;

        namespace Kiosk;

        public sealed record Lantern(int Id, string Name);

        public static class Startup
        {
            public static void Map(WebApplication app)
            {
                // A writing request without the header is refused; a reading one passes without it.
                app.Use(async (context, next) =>
                {
                    var method = context.Request.Method;
                    var reading = HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method);
                    if (reading && context.Request.Headers.ContainsKey("X-CSRF-Protection"))
                    {
                        // Not what the backend asks for: the client must not send it here.
                        context.Response.StatusCode = StatusCodes.Status400BadRequest;
                        return;
                    }
                    if (!reading && context.Request.Headers["X-CSRF-Protection"] != "1")
                    {
                        context.Response.StatusCode = StatusCodes.Status403Forbidden;
                        return;
                    }
                    await next(context);
                });
            }
        }

        [ApiController, Route("lanterns")]
        public sealed class LanternsController : ControllerBase
        {
            [HttpGet("{id:int}")] public Lantern Get(int id) => new(id, "read");
            [HttpPost] public Lantern Create(Lantern lantern) => lantern;
            [HttpPut("{id:int}")] public Lantern Replace(int id, Lantern lantern) => lantern with { Id = id };
            [HttpPatch("{id:int}")] public Lantern Rename(int id, [FromQuery] string name) => new(id, name);
            [HttpDelete("{id:int}")] public IActionResult Remove(int id) => NoContent();
            [HttpPost("upload")] public string Upload(IFormFile file) => file.FileName;
        }
        """;

    private const string Script = """
        import { createBackendClient } from "./client";
        import { createLanternsClient } from "./rest-client";
        import type { HttpRequest } from "./runtime/http-adapter";
        import { createHttpAdapter } from "./runtime/http-client";

        function print(...values: unknown[]): void {
            console.log(values.map(v => typeof v === "string" ? v : JSON.stringify(v)).join(" "));
        }

        const reading = ["GET", "HEAD", "OPTIONS"];
        const csrf = (request: HttpRequest) => (reading.includes(request.method) ? {} : { "X-CSRF-Protection": "1" });

        async function all(rest: ReturnType<typeof createLanternsClient>): Promise<unknown[]> {
            return [
                await rest.get(1),
                await rest.create({ Id: 2, Name: "new" }),
                await rest.replace(3, { Id: 0, Name: "put" }),
                await rest.rename(4, { name: "patched" }),
                await rest.remove(5),
                await rest.upload({ file: new File(["x"], "lantern.txt") }),
            ].map((r) => r.status);
        }

        async function main(): Promise<void> {
            const methods: string[] = [];
            const entry = createBackendClient({
                baseUrl: url,
                headers: async (request) => {
                    methods.push(`${request.operation.action} ${request.method}`);
                    return csrf(request);
                },
            });
            print("entry point", await all(entry.rest.lanterns), methods);

            // Next to the token of accessTokenFactory, which still goes with every request.
            print("with a token", await all(createBackendClient({ baseUrl: url, accessTokenFactory: () => "t", headers: csrf }).rest.lanterns));

            print("adapter", await all(createLanternsClient(createHttpAdapter({ baseUrl: url, headers: csrf }))));

            // Without the header: the writing requests are refused.
            print("without", await all(createLanternsClient(createHttpAdapter({ baseUrl: url, headers: () => ({}) }))));
        }

        main().catch((e: unknown) => print("failed:", e instanceof Error ? e.message : e));
        """;

    [TypeScriptFact(Timeout = 60_000)]
    public async Task A_Header_For_The_Writing_Methods_Reaches_A_Backend_That_Requires_It()
    {
        var files = RecordedRequests.Generate(InlineBackend.Compile(Backend));
        await using var backend = await InlineBackend.HostAsync(Backend, listen: true);
        var script = $"const url = \"{backend.BaseUrl}\";\n" + Script;
        // The backend answers on thread-pool threads while Node runs.
        var output = await Task.Run(() => TypeScriptCheck.Run([.. files.Select(f => (f.RelativePath, f.Contents)), ("main.ts", script)], "main.ts"));
        var lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        Assert.Equal(
            [
                """entry point [200,200,200,200,204,200] ["get GET","create POST","replace PUT","rename PATCH","remove DELETE","upload POST"]""",
                "with a token [200,200,200,200,204,200]",
                "adapter [200,200,200,200,204,200]",
                "without [200,403,403,403,403,403]",
            ],
            lines);
    }
}
