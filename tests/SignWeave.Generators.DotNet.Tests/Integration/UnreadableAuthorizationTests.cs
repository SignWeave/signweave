using System.Net.Http.Headers;
using System.Text;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #266: a backend whose fallback policy is built in a local variable, which the generator cannot
/// read (<c>SW2009</c>), hosted (<see cref="SessionBackend.WithUnreadableFallbackPolicy"/>). The
/// server answers 401 for the operations it guards, so the generator takes it as authorization of
/// unknown content: those operations have a 401 and a 403 arm, the anonymous sign-in has neither.
/// </summary>
public sealed class UnreadableAuthorizationTests
{
    private static string TokenFor(string subject) => new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
    {
        Claims = new Dictionary<string, object> { ["sub"] = subject },
        Expires = DateTime.UtcNow.AddMinutes(5),
        SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(SessionBackend.SigningKey)), SecurityAlgorithms.HmacSha256),
    });

    [Fact]
    public async Task The_Server_Answers_401_For_What_The_Policy_Guards_And_Not_For_What_Allows_Anonymous_Access()
    {
        await using var backend = await InlineBackend.HostAsync(SessionBackend.WithUnreadableFallbackPolicy);

        using var none = await backend.Http.GetAsync("/notes/mine");
        Assert.Equal(401, (int)none.StatusCode);

        using var signed = new HttpRequestMessage(HttpMethod.Get, "/notes/mine");
        signed.Headers.Authorization = new AuthenticationHeaderValue("Bearer", TokenFor("ann"));
        using var mine = await backend.Http.SendAsync(signed);
        Assert.Equal(200, (int)mine.StatusCode);

        using var wrong = await backend.Http.PostAsync("/session", new StringContent("""{"user":"ann","password":"wrong"}""", Encoding.UTF8, "application/json"));
        Assert.Equal(401, (int)wrong.StatusCode);
        Assert.Equal("", await wrong.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task The_Client_Has_The_401_And_403_Arms_Where_The_Policy_Guards()
    {
        var client = InlineDotNetClient.Generate(SessionBackend.WithUnreadableFallbackPolicy);
        await using var backend = await InlineBackend.HostAsync(SessionBackend.WithUnreadableFallbackPolicy);

        Assert.Contains(client.Diagnostics, d => d.Code == "SW2009" && d.Subject == "responses.fallbackAuthorization");
        Assert.Contains("public sealed record Unauthorized(global::Backend.Client.Contracts.Refusal? Value) : NotesMineResult(401);", client.RestClients, StringComparison.Ordinal);
        Assert.Contains("public sealed record Forbidden() : NotesMineResult(403);", client.RestClients, StringComparison.Ordinal);
        Assert.DoesNotContain("public sealed record Forbidden() : SessionOpenResult(403);", client.RestClients, StringComparison.Ordinal);
        Assert.Equal("GET /notes/mine → Unauthorized { Value = Refusal { Reason = no token } }", await client.CallAsync(backend, "NotesClient", "MineAsync"));
        Assert.Equal("POST /session → Unauthorized { }", await client.CallAsync(backend, "SessionClient", "OpenAsync", client.Create("Credentials", "ann", "wrong")));
    }

    [Fact]
    public async Task A_Global_AuthorizeFilter_That_Cannot_Be_Read_Gives_The_Arms_The_Server_Answers_With()
    {
        // The filter comes from a delegate: seen, and not read. The server guards every action
        // without [AllowAnonymous] and combines the filter with [Authorize(Roles = "admin")].
        var source = GlobalAuthorizeFilterPremiseTests.Backend("((System.Func<AuthorizeFilter>)(() => new AuthorizeFilter()))()");
        var client = InlineDotNetClient.Generate(source);
        await using var backend = await InlineBackend.HostAsync(source);

        Assert.Contains(client.Diagnostics, d => d.Code == "SW2009" && d.Subject == "responses.controllerAuthorization");
        using (var plain = await backend.Http.GetAsync("/plain"))
            Assert.Equal(401, (int)plain.StatusCode);
        using (var open = await backend.Http.GetAsync("/plain/open"))
            Assert.Equal(200, (int)open.StatusCode);
        Assert.Contains("public sealed record Unauthorized() : PlainGetResult(401);", client.RestClients, StringComparison.Ordinal);
        Assert.Contains("public sealed record Forbidden() : PlainGetResult(403);", client.RestClients, StringComparison.Ordinal);
        Assert.Contains("public sealed record Forbidden() : PlainAdminResult(403);", client.RestClients, StringComparison.Ordinal);
        Assert.Equal("string", client.Success("PlainOpenResult"));
        Assert.Equal("GET /plain → Unauthorized { }", await client.CallAsync(backend, "PlainClient", "GetAsync"));
    }
}
