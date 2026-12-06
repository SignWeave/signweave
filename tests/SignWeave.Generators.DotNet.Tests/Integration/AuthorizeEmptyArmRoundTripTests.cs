using System.Text.Json;
using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #344: the middleware's empty 401 or 403 under <c>[Authorize]</c> next to a body something else
/// types. Pins what a hosted backend answers in the set-ups of status code pages and
/// <c>AddProblemDetails()</c>, before and after authorization, and holds the generated client to
/// it: with both calls the arm has the pages' <c>ProblemDetails</c> next to the typed body.
/// </summary>
public sealed class AuthorizeEmptyArmRoundTripTests
{
    private static readonly Lazy<InlineDotNetClient> Client = new(() => InlineDotNetClient.Generate(AuthorizeEmptyArmBackends.Kiosk(AuthorizeEmptyArmBackends.PagesBefore)));

    private const string Contracts = "global::Backend.Client.Contracts.";

    private const string Denial = "{\"flavor\":\"sour\",\"reason\":\"No key\"}";

    [Theory]
    [InlineData(AuthorizeEmptyArmBackends.PagesBefore, "401 application/problem+json title", "403 application/problem+json title")]
    [InlineData(AuthorizeEmptyArmBackends.PagesAfter, "401  ", "403  ")]
    [InlineData(AuthorizeEmptyArmBackends.PagesOnly, "401 text/plain Status Code: 401; Unauthorized", "403 text/plain Status Code: 403; Forbidden")]
    [InlineData(AuthorizeEmptyArmBackends.ProblemDetailsOnly, "401  ", "403  ")]
    [InlineData(AuthorizeEmptyArmBackends.Neither, "401  ", "403  ")]
    public async Task Status_Code_Pages_Fill_The_Middleware_s_Answer_Where_They_Run_Before_It_And_The_Typed_One_Arrives_As_It_Is(string setup, string challenge, string forbid)
    {
        await using var backend = await InlineBackend.HostAsync(AuthorizeEmptyArmBackends.Kiosk(setup));

        Assert.Equal(challenge, await AnswerAsync(backend, HttpMethod.Get, "vault/0"));
        Assert.Equal(forbid, await AnswerAsync(backend, HttpMethod.Post, "vault/0/guard?caller=ann"));
        Assert.Equal("401 application/json " + Denial, await AnswerAsync(backend, HttpMethod.Get, "vault/1?caller=ann"));
        Assert.Equal("403 application/json " + Denial, await AnswerAsync(backend, HttpMethod.Post, "vault/1/guard?caller=ann&roles=keeper"));
    }

    [Theory]
    [InlineData(AuthorizeEmptyArmBackends.PagesBefore, "401 application/problem+json title Location=/Account/Login", "403 application/problem+json title Location=/Account/AccessDenied")]
    [InlineData(AuthorizeEmptyArmBackends.PagesAfter, "401   Location=/Account/Login", "403   Location=/Account/AccessDenied")]
    public async Task A_Cookie_Scheme_s_Redirecting_401_And_403_Are_Filled_Alike(string setup, string challenge, string forbid)
    {
        // Under [ApiController] the cookie scheme answers 401 and 403 with a Location (#335):
        // empty answers of that status, which the pages fill as they fill any other.
        await using var backend = await InlineBackend.HostAsync(AuthorizeEmptyArmBackends.CookieKiosk(setup));
        using var enter = await backend.Http.PostAsync("gate/enter?caller=ann", null);
        var cookie = string.Join("; ", enter.Headers.GetValues("Set-Cookie").Select(c => c.Split(';')[0]));

        Assert.Equal(challenge, await AnswerAsync(backend, HttpMethod.Get, "vault/0"));
        Assert.Equal(forbid, await AnswerAsync(backend, HttpMethod.Post, "vault/0/guard", cookie));
    }

    /// <summary>The status, the media type, the body and a Location; for a problem only that it has a <c>title</c>.</summary>
    private static async Task<string> AnswerAsync(InlineBackend backend, HttpMethod method, string path, string? cookie = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (cookie is not null)
            request.Headers.Add("Cookie", cookie);
        using var response = await backend.Http.SendAsync(request);
        var body = (await response.Content.ReadAsStringAsync()).Trim();
        if (body.Contains("\"title\"", StringComparison.Ordinal) && !body.Contains("flavor", StringComparison.Ordinal))
            body = "title";
        var location = response.Headers.Location is { } l ? " Location=" + l.AbsolutePath : "";
        return $"{(int)response.StatusCode} {response.Content.Headers.ContentType?.MediaType} {body}{location}";
    }

    [Fact]
    public void The_Arm_Has_The_ProblemDetails_Next_To_The_Typed_Body()
    {
        var client = Client.Value;

        var both = $"({Contracts}ProblemDetails? ProblemDetails = null, {Contracts}DenialProblem? DenialProblem = null)";
        Assert.Contains($"public sealed record Unauthorized{both} : VaultGetResult(401);", client.RestClients, StringComparison.Ordinal);
        Assert.Contains($"public sealed record Forbidden{both} : VaultGuardResult(403);", client.RestClients, StringComparison.Ordinal);
        Assert.Contains($"public sealed record Unauthorized{both} : VaultPassResult(401);", client.RestClients, StringComparison.Ordinal);
        // A ProblemDetails of the backend's own: not told apart.
        Assert.Contains("public sealed record Unauthorized(global::System.Text.Json.JsonElement? Value) : VaultRefuseResult(401);", client.RestClients, StringComparison.Ordinal);
        Assert.Equal(["Vault.Refuse"], client.Diagnostics.Where(d => d.Code == "SW2004").Select(d => d.Subject));
        // Where nothing types the status, the derived arm is as before.
        Assert.Contains($"public sealed record Unauthorized({Contracts}ProblemDetails? Value) : VaultGuardResult(401);", client.RestClients, StringComparison.Ordinal);
        Assert.Contains($"public sealed record Unauthorized({Contracts}ProblemDetails? Value) : VaultPlainResult(401);", client.RestClients, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(AuthorizeEmptyArmBackends.PagesOnly)]
    [InlineData(AuthorizeEmptyArmBackends.ProblemDetailsOnly)]
    [InlineData(AuthorizeEmptyArmBackends.Neither)]
    public void Without_Status_Code_Pages_That_Write_ProblemDetails_The_Arm_Is_The_Typed_Body_Optional(string setup)
    {
        var client = InlineDotNetClient.Generate(AuthorizeEmptyArmBackends.Kiosk(setup));

        var denial = $"({Contracts}DenialProblem? Value)";
        Assert.Contains($"public sealed record Unauthorized{denial} : VaultGetResult(401);", client.RestClients, StringComparison.Ordinal);
        Assert.Contains($"public sealed record Forbidden{denial} : VaultGuardResult(403);", client.RestClients, StringComparison.Ordinal);
        Assert.Contains($"public sealed record Unauthorized{denial} : VaultPassResult(401);", client.RestClients, StringComparison.Ordinal);
        Assert.Contains($"public sealed record Unauthorized({Contracts}RefusalProblem? Value) : VaultRefuseResult(401);", client.RestClients, StringComparison.Ordinal);
        Assert.Contains("public sealed record Unauthorized() : VaultPlainResult(401);", client.RestClients, StringComparison.Ordinal);
        Assert.DoesNotContain(client.Diagnostics, d => d.Code == "SW2004");
    }

    [Theory]
    [InlineData("GetAsync", "Unauthorized")]
    [InlineData("PassAsync", "Unauthorized")]
    [InlineData("GuardAsync", "Forbidden")]
    public async Task Each_Answer_Arrives_In_Its_Form(string method, string arm)
    {
        var client = Client.Value;
        await using var backend = await InlineBackend.HostAsync(AuthorizeEmptyArmBackends.Kiosk(AuthorizeEmptyArmBackends.PagesBefore));
        var guard = method == "GuardAsync";

        // The middleware's answer: no caller, or one without the role.
        var (_, filled) = await client.ResultAsync(backend, "VaultClient", method, guard ? [0, "ann", null] : [0, null]);
        // The action's own: an authenticated caller, with the role.
        var (_, typed) = await client.ResultAsync(backend, "VaultClient", method, guard ? [1, "ann", "keeper"] : [1, "ann"]);

        Assert.Equal(arm, filled!.GetType().Name);
        Assert.Equal(arm, Member(Member(filled, "ProblemDetails")!, "Title"));
        Assert.Null(Member(filled, "DenialProblem"));
        Assert.Equal(arm, typed!.GetType().Name);
        Assert.Null(Member(typed, "ProblemDetails"));
        Assert.Equal("sour", Member(Member(typed, "DenialProblem")!, "Flavor"));
    }

    [Fact]
    public async Task Where_The_Pages_Run_After_Authorization_The_Middleware_s_Answer_Arrives_Without_A_Body()
    {
        // The order is not read: the same client, whose ProblemDetails form never arrives here.
        Assert.Equal(Client.Value.RestClients, InlineDotNetClient.Generate(AuthorizeEmptyArmBackends.Kiosk(AuthorizeEmptyArmBackends.PagesAfter)).RestClients);
        await using var backend = await InlineBackend.HostAsync(AuthorizeEmptyArmBackends.Kiosk(AuthorizeEmptyArmBackends.PagesAfter));

        var (_, empty) = await Client.Value.ResultAsync(backend, "VaultClient", "GetAsync", 0, null);
        var (_, typed) = await Client.Value.ResultAsync(backend, "VaultClient", "GetAsync", 1, "ann");

        Assert.Equal("Unauthorized", empty!.GetType().Name);
        Assert.Null(Member(empty, "ProblemDetails"));
        Assert.Null(Member(empty, "DenialProblem"));
        Assert.Equal("sour", Member(Member(typed!, "DenialProblem")!, "Flavor"));
    }

    [Fact]
    public async Task Bodies_Nothing_Tells_Apart_Arrive_As_Json()
    {
        var client = Client.Value;
        await using var backend = await InlineBackend.HostAsync(AuthorizeEmptyArmBackends.Kiosk(AuthorizeEmptyArmBackends.PagesBefore));

        var (_, filled) = await client.ResultAsync(backend, "VaultClient", "RefuseAsync", 0, null);
        var (_, typed) = await client.ResultAsync(backend, "VaultClient", "RefuseAsync", 1, "ann");

        Assert.Equal("Unauthorized", ((JsonElement)Member(filled!, "Value")!).GetProperty("title").GetString());
        Assert.Equal("bitter", ((JsonElement)Member(typed!, "Value")!).GetProperty("flavor").GetString());
    }

    private static object? Member(object value, string name) => value.GetType().GetProperty(name)!.GetValue(value);
}
