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
            [null, null, null, null, null, null, Ann, Ann, Admin, null, Ann]);

        Assert.Equal(11, results.Count);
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
    }

    private static (int Status, string? Code) StatusAndCode(JsonElement result)
        => (result.GetProperty("status").GetInt32(), result.GetProperty("body").GetProperty("code").GetString());
}
