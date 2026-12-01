using System.Net.Http.Headers;
using System.Text;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #266, the premise: the TypeScript adapter sends the token with an anonymous operation too,
/// and does not call onUnauthorized for its 401. That holds because ASP.NET Core ignores an
/// invalid token on an <c>[AllowAnonymous]</c> action: JWT bearer authentication fails, nothing
/// challenges, and the action answers. The exception is an <c>OnAuthenticationFailed</c> of the
/// application's that writes a 401 itself.
/// </summary>
public sealed class AnonymousTokenPremiseTests
{
    private static string TokenFor(string subject, int minutes) => new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
    {
        Claims = new Dictionary<string, object> { ["sub"] = subject },
        NotBefore = DateTime.UtcNow.AddMinutes(Math.Min(0, minutes) - 1),
        Expires = DateTime.UtcNow.AddMinutes(minutes),
        SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(SessionBackend.SigningKey)), SecurityAlgorithms.HmacSha256),
    });

    /// <summary>The status and the body of a request with <paramref name="token"/> as its bearer token.</summary>
    private static async Task<string> SendAsync(InlineBackend backend, string method, string path, string? token, string? json = null)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (token is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (json is not null)
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        try
        {
            using var response = await backend.Http.SendAsync(request);
            var body = await response.Content.ReadAsStringAsync();
            return $"{(int)response.StatusCode} {(body.StartsWith("{\"accessToken\"", StringComparison.Ordinal) ? "session" : body)}".TrimEnd();
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return e.GetType().Name;
        }
    }

    private static Task<string> SignInAsync(InlineBackend backend, string? token, string password = "secret")
        => SendAsync(backend, "POST", "/session", token, $$"""{"user":"ann","password":"{{password}}"}""");

    [Theory]
    [InlineData(null)]
    [InlineData("garbage")]
    [InlineData("expired")]
    public async Task An_Invalid_Token_Is_Ignored_On_An_Anonymous_Action(string? kind)
    {
        await using var backend = await InlineBackend.HostAsync(SessionBackend.Source);
        var token = kind == "expired" ? TokenFor("ann", -5) : kind;

        Assert.Equal("200 session", await SignInAsync(backend, token));
        // A wrong password is the action's own 401, whatever token is sent.
        Assert.Equal("401", await SignInAsync(backend, token, "wrong"));
        // The protected action challenges: the middleware's 401, with its body.
        Assert.Equal(kind is null ? "401 {\"reason\":\"no token\"}" : "401 {\"reason\":\"invalid token\"}", await SendAsync(backend, "GET", "/notes/mine", token));
    }

    [Fact]
    public async Task A_Valid_Token_Is_Accepted_On_Both()
    {
        await using var backend = await InlineBackend.HostAsync(SessionBackend.Source);
        var token = TokenFor("ann", 5);

        Assert.Equal("200 session", await SignInAsync(backend, token));
        Assert.Equal("200 ann", await SendAsync(backend, "GET", "/notes/mine", token));
    }

    /// <summary>
    /// The exception: an <c>OnAuthenticationFailed</c> that writes a 401 answers an anonymous
    /// action as well, since authentication runs before anyone knows the action is anonymous.
    /// The action still runs, fails to write to a response that has started, and the server
    /// aborts the response: the status 401 arrives, its body does not end.
    /// </summary>
    [Fact(Timeout = 30_000)]
    public async Task An_OnAuthenticationFailed_That_Writes_A_401_Answers_An_Anonymous_Action_Too()
    {
        await using var backend = await InlineBackend.HostAsync(SessionBackend.WithFailedAuthenticationWritten, listen: true);

        Assert.Equal("200 session", await SignInAsync(backend, null));

        using var request = new HttpRequestMessage(HttpMethod.Post, "/session")
        {
            Content = new StringContent("""{"user":"ann","password":"secret"}""", Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "garbage");
        using var response = await backend.Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        Assert.Equal(401, (int)response.StatusCode);
        await Assert.ThrowsAsync<HttpRequestException>(() => response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task An_OnAuthenticationFailed_That_Only_Sets_401_Is_Overwritten_By_The_Action()
    {
        await using var backend = await InlineBackend.HostAsync(SessionBackend.WithFailedAuthenticationStatus);

        Assert.Equal("200 session", await SignInAsync(backend, "garbage"));
    }
}
