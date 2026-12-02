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
/// #53, ADR 0032, end to end for the TypeScript client: a hosted backend with a fallback policy
/// and status code pages that write ProblemDetails. The generated client's requests are sent to
/// that backend, and what it answers is what the client then reads
/// (<see cref="ReplayedResponses"/>): the 401 of an action without <c>[Authorize]</c> and the
/// ProblemDetails of an empty error arrive in arms, none in the catch-all arm.
/// </summary>
public sealed class AppWideResponsesRoundTripTests
{
    private const string Script = """
        import { createAppWideClient } from "./rest-client";
        import { adapter } from "./recorder";

        const api = createAppWideClient(adapter);

        async function main() {
            const calls = [
                () => api.plain(),
                () => api.plain(),
                () => api.get(0),
                () => api.get(5),
                () => api.admin(),
                () => api.open(),
                () => api.touch(),
                () => api.touch(),
            ];
            for (const call of calls) console.log("RESULT " + JSON.stringify(await call()));
        }
        main();
        """;

    private static readonly Dictionary<string, string> Ann = new() { ["X-User"] = "ann" };

    [TypeScriptFact]
    public async Task Every_Answer_Of_The_Backend_Arrives_In_The_Arm_Of_Its_Status()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        AppWideResponsesBackend.Startup.AddBackend(builder.Services).ConfigureApplicationPartManager(parts =>
        {
            parts.ApplicationParts.Clear();
            parts.ApplicationParts.Add(new AssemblyPart(typeof(AppWideResponsesBackend.Startup).Assembly));
        });
        builder.Services.AddAuthentication(HeaderAuthentication.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, HeaderAuthentication>(HeaderAuthentication.SchemeName, null);
        await using var app = builder.Build();
        AppWideResponsesBackend.Startup.UseBackend(app);
        await app.StartAsync();

        var results = await ReplayedResponses.RoundTripAsync(
            RecordedRequests.Generate("AppWideResponsesBackend.cs", validationArm: true),
            Script,
            app,
            [null, Ann, Ann, Ann, Ann, null, Ann, null]);

        Assert.Equal(8, results.Count);
        Assert.All(results, r => Assert.False(r.ValueKind == JsonValueKind.Object && r.TryGetProperty("unexpected", out _), r.GetRawText()));

        // The fallback policy: 401 for an action without [Authorize], filled by the pages.
        Assert.Equal((401, 401), StatusAndProblem(results[0]));
        Assert.Equal(200, results[1].GetProperty("status").GetInt32());
        // An action's own empty 404, filled by the pages.
        Assert.Equal((404, 404), StatusAndProblem(results[2]));
        Assert.Equal(5, results[3].GetProperty("body").GetProperty("id").GetInt32());
        // The middleware's 403.
        Assert.Equal((403, 403), StatusAndProblem(results[4]));
        // An anonymous operation has one arm, and its result is that arm (#292).
        Assert.Equal("""{"status":200,"body":{"id":1}}""", results[5].GetRawText());
        // An action without a result (#213): 200 for a caller, 401 without one.
        Assert.Equal("""{"status":200}""", results[6].GetRawText());
        Assert.Equal(401, results[7].GetProperty("status").GetInt32());
    }

    /// <summary>The status of the arm, and the <c>status</c> member of the ProblemDetails in its body.</summary>
    private static (int Status, int Problem) StatusAndProblem(JsonElement result)
        => (result.GetProperty("status").GetInt32(), result.GetProperty("body").GetProperty("status").GetInt32());
}
