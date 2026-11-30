using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using SignWeave.Tests.Shared;
using TestAuthentication;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #194, ADR 0032, end to end for the TypeScript client: a hosted backend writes its errors in
/// an exception middleware and an authorization result handler and declares their body once.
/// The generated client's requests are sent to that backend, and what the backend answers is
/// what the client then reads (<see cref="ReplayedResponses"/>): every error arrives as the
/// typed arm of its status, none in the catch-all arm.
/// </summary>
public sealed class ErrorBodiesRoundTripTests
{
    private const string Script = """
        import { createErrorBodiesOrdersClient } from "./rest-client";
        import { adapter } from "./recorder";

        const orders = createErrorBodiesOrdersClient(adapter);

        async function main() {
            const calls = [
                () => orders.get(-1),
                () => orders.get(0),
                () => orders.get(7),
                () => orders.touch(),
                () => orders.open(),
                () => orders.mine(),
                () => orders.mine(),
                () => orders.delete(1),
                () => orders.delete(1),
                () => orders.session(false),
                () => orders.session(true),
                // #261: an action's own error arm and the global arm of the same status.
                () => orders.label(0),
                () => orders.label(0),
                () => orders.label(-1),
                () => orders.note(0),
                () => orders.note(-1),
                () => orders.check(0),
                () => orders.check(-1),
                () => orders.find(0),
                () => orders.find(-1),
                () => orders.lookup(0),
                () => orders.lookup(-1),
                () => orders.locate(0),
                () => orders.locate(-1),
            ];
            for (const call of calls) console.log("RESULT " + JSON.stringify(await call()));
        }
        main();
        """;

    private static readonly Dictionary<string, string> Ann = new() { ["X-User"] = "ann" };
    private static readonly Dictionary<string, string> Admin = new() { ["X-User"] = "ann", ["X-Roles"] = "admin" };

    [TypeScriptFact]
    public async Task Every_Answer_Of_The_Backend_Arrives_In_The_Arm_Of_Its_Status()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        ErrorBodiesBackend.Startup.AddBackend(builder.Services).ConfigureApplicationPartManager(parts =>
        {
            parts.ApplicationParts.Clear();
            parts.ApplicationParts.Add(new AssemblyPart(typeof(ErrorBodiesBackend.Startup).Assembly));
        });
        builder.Services.AddAuthentication(HeaderAuthentication.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, HeaderAuthentication>(HeaderAuthentication.SchemeName, null);
        await using var app = builder.Build();
        ErrorBodiesBackend.Startup.UseBackend(app);
        await app.StartAsync();

        var results = await ReplayedResponses.RoundTripAsync(
            RecordedRequests.Generate("ErrorBodiesBackend.cs", validationArm: true),
            Script,
            app,
            [null, null, null, null, null, null, Ann, Ann, Admin, null, Ann,
             null, JsonOnly, null, null, null, null, null, null, null, null, null, null, null]);

        Assert.Equal(24, results.Count);
        Assert.All(results, r => Assert.False(r.TryGetProperty("unexpected", out _), r.GetRawText()));

        // What the exception middleware writes, for an action that declares no error.
        Assert.Equal((400, "invalid"), StatusAndCode(results[0]));
        Assert.Equal((500, "failed"), StatusAndCode(results[1]));
        Assert.Equal(7, results[2].GetProperty("body").GetProperty("id").GetInt32());
        // An action without a result (#213), and an anonymous one.
        Assert.Equal("""{"status":200}""", results[3].GetRawText());
        Assert.Equal(200, results[4].GetProperty("status").GetInt32());
        // What the authorization result handler writes, in the derived arms.
        Assert.Equal((401, "unauthenticated"), StatusAndCode(results[5]));
        Assert.Equal(200, results[6].GetProperty("status").GetInt32());
        Assert.Equal((403, "forbidden"), StatusAndCode(results[7]));
        Assert.Equal("""{"status":204}""", results[8].GetRawText());
        // The middleware's 401 and the action's own, empty one share the arm.
        Assert.Equal((401, "unauthenticated"), StatusAndCode(results[9]));
        Assert.Equal("""{"status":401}""", results[10].GetRawText());

        // #261. The action's own text, written as text/plain (no Accept) and as a JSON string
        // (Accept: application/json), and the middleware's ErrorInfo, in one arm.
        Assert.Equal("""{"status":400,"body":"There is no order 0."}""", results[11].GetRawText());
        Assert.Equal("""{"status":400,"body":"There is no order 0."}""", results[12].GetRawText());
        Assert.Equal((400, "invalid"), StatusAndCode(results[13]));
        // A typed BadRequest<string>, always a JSON string.
        Assert.Equal("""{"status":400,"body":"There is no order 0."}""", results[14].GetRawText());
        Assert.Equal((400, "invalid"), StatusAndCode(results[15]));
        // A problem of the action's own.
        Assert.Equal("There is no order 0.", results[16].GetProperty("body").GetProperty("title").GetString());
        Assert.Equal((400, "invalid"), StatusAndCode(results[17]));
        // An empty 404 of the action's own, and the middleware's with its body.
        Assert.Equal("""{"status":404}""", results[18].GetRawText());
        Assert.Equal((404, "missing"), StatusAndCode(results[19]));
        // The action's own 404 with the global body.
        Assert.Equal((404, "unknown"), StatusAndCode(results[20]));
        Assert.Equal((404, "missing"), StatusAndCode(results[21]));
        // The ProblemDetails MVC writes into the action's own NotFound(), and the middleware's body.
        Assert.Equal("Not Found", results[22].GetProperty("body").GetProperty("title").GetString());
        Assert.Equal((404, "missing"), StatusAndCode(results[23]));
    }

    [TypeScriptFact]
    public void The_Arms_Are_Typed_With_The_Bodies_Of_Both()
    {
        var client = RecordedRequests.Generate("ErrorBodiesBackend.cs", validationArm: true).Single(f => f.RelativePath == "rest-client.ts").Contents;

        Assert.Contains("{ status: 400; body?: string | ErrorInfo; unexpected?: false }", client, StringComparison.Ordinal);
        Assert.Contains("{ status: 400; body?: ProblemDetails | ErrorInfo; unexpected?: false }", client, StringComparison.Ordinal);
        Assert.Contains("{ status: 404; body?: ErrorInfo; unexpected?: false }", client, StringComparison.Ordinal);
        Assert.Contains("{ status: 404; body?: ProblemDetails | ErrorInfo; unexpected?: false }", client, StringComparison.Ordinal);
    }

    private static readonly Dictionary<string, string> JsonOnly = new() { ["Accept"] = "application/json" };

    private static (int Status, string? Code) StatusAndCode(JsonElement result)
        => (result.GetProperty("status").GetInt32(), result.GetProperty("body").GetProperty("code").GetString());
}
