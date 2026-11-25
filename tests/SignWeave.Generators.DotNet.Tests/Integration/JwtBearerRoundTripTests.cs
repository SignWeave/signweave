using System.Net;
using System.Text;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #77: the façade's bearer-token path at run time (ADR 0012), against a backend that
/// authenticates with JWT bearer tokens, a controller and a hub with <c>[Authorize]</c>, as an
/// application does: the REST clients set the token on every request (#89), also on one sent
/// with an <see cref="HttpClient"/> of the caller's, and a hub connection gets it when it connects (SignalR's
/// <c>access_token</c> query value, which the backend reads for <c>/hubs</c>). A token that
/// changes reaches REST at once and a hub after <c>RestartAsync</c>; without one REST answers with
/// its 401 arm and connecting throws an <see cref="HttpRequestException"/> with status 401.
/// </summary>
public sealed class JwtBearerRoundTripTests
{
    private const string SigningKey = "a-signing-key-for-the-tests-that-is-long-enough-0123456789";

    private const string Source = """
        using System.Text;
        using Microsoft.AspNetCore.Authentication.JwtBearer;
        using Microsoft.AspNetCore.Authorization;
        using Microsoft.AspNetCore.Builder;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.AspNetCore.SignalR;
        using Microsoft.Extensions.DependencyInjection;
        using Microsoft.IdentityModel.Tokens;

        namespace Backend;

        public static class Startup
        {
            public static void Configure(IServiceCollection services)
            {
                services.AddSignalR();
                services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(o =>
                {
                    o.MapInboundClaims = false;
                    o.TokenValidationParameters = new TokenValidationParameters
                    {
                        ValidateIssuer = false,
                        ValidateAudience = false,
                        IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes("KEY")),
                    };
                    // SignalR sends the token as access_token in the query of its requests.
                    o.Events = new JwtBearerEvents
                    {
                        OnMessageReceived = ctx =>
                        {
                            var token = ctx.Request.Query["access_token"];
                            if (!string.IsNullOrEmpty(token) && ctx.HttpContext.Request.Path.StartsWithSegments("/hubs"))
                                ctx.Token = token;
                            return Task.CompletedTask;
                        },
                    };
                });
                services.AddAuthorization();
            }

            public static void Map(WebApplication app) => app.MapHub<SecretHub>("/hubs/secret");
        }

        [ApiController, Route("api/me"), Authorize]
        public sealed class MeController : ControllerBase
        {
            [HttpGet]
            public string Get() => User.FindFirst("sub")!.Value;
        }

        public interface ISecretEvents { }

        [Authorize]
        public class SecretHub : Hub<ISecretEvents>
        {
            public string Who() => Context.User!.FindFirst("sub")!.Value;
        }
        """;

    private static readonly string Backend = Source.Replace("KEY", SigningKey, StringComparison.Ordinal);

    private static readonly Lazy<InlineHubClient> Client = new(() => InlineHubClient.Generate(Backend));

    /// <summary>A token the backend accepts, for the user <paramref name="subject"/>.</summary>
    private static string TokenFor(string subject) => new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
    {
        Claims = new Dictionary<string, object> { ["sub"] = subject },
        Expires = DateTime.UtcNow.AddMinutes(5),
        SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(SigningKey)), SecurityAlgorithms.HmacSha256),
    });

    /// <summary>The façade, whose <c>AccessTokenProvider</c> answers with what <paramref name="token"/> holds at the time.</summary>
    private static IAsyncDisposable Connect(InlineBackend backend, Func<string?> token)
        => Client.Value.Connect(backend, o => o.AccessTokenProvider = (Func<CancellationToken, Task<string?>>)(_ => Task.FromResult(token())));

    /// <summary>What <c>client.Rest.Me.GetAsync()</c> answers: the arm's name, and the value of an <c>Ok</c>.</summary>
    private static async Task<string> MeAsync(IAsyncDisposable facade)
    {
        dynamic rest = facade.GetType().GetProperty("Rest")!.GetValue(facade)!;
        object result = await rest.Me.GetAsync(CancellationToken.None);
        return result.GetType().Name + (result.GetType().GetProperty("Value")?.GetValue(result) is { } value ? $" {value}" : "");
    }

    [Fact(Timeout = 30_000)]
    public async Task The_Token_Goes_With_Every_Rest_Request_And_A_New_One_At_Once()
    {
        await using var backend = await InlineBackend.HostAsync(Backend, listen: true);
        var token = TokenFor("ann");
        await using var facade = Connect(backend, () => token);

        Assert.Equal("Ok ann", await MeAsync(facade));
        token = TokenFor("bob");
        Assert.Equal("Ok bob", await MeAsync(facade));
    }

    [Fact(Timeout = 30_000)]
    public async Task Through_An_HttpClient_Of_The_Caller_The_Token_Goes_With_Rest_And_The_Hub()
    {
        await using var backend = await InlineBackend.HostAsync(Backend, listen: true);
        var token = TokenFor("ann");
        using var http = new HttpClient();
        await using var facade = Client.Value.Connect(backend, o =>
        {
            o.AccessTokenProvider = (Func<CancellationToken, Task<string?>>)(_ => Task.FromResult<string?>(token));
            o.HttpClient = http;
        });

        Assert.Equal("Ok ann", await MeAsync(facade));
        token = TokenFor("bob");
        Assert.Equal("Ok bob", await MeAsync(facade));
        Assert.Equal("bob", await InlineHubClient.Hub(facade, "Secret").WhoAsync(CancellationToken.None));
        Assert.Null(http.DefaultRequestHeaders.Authorization);
    }

    [Fact(Timeout = 30_000)]
    public async Task Without_A_Token_Rest_Answers_With_Its_401_Arm()
    {
        await using var backend = await InlineBackend.HostAsync(Backend, listen: true);
        await using var facade = Connect(backend, () => null);

        Assert.Equal("Unauthorized", await MeAsync(facade));
    }

    [Fact(Timeout = 30_000)]
    public async Task The_Hub_Connects_With_The_Token_And_With_A_New_One_After_RestartAsync()
    {
        await using var backend = await InlineBackend.HostAsync(Backend, listen: true);
        var token = TokenFor("ann");
        await using var facade = Connect(backend, () => token);
        var hub = InlineHubClient.Hub(facade, "Secret");

        Assert.Equal("ann", await hub.WhoAsync(CancellationToken.None));

        // The connection read its token when it connected; it stays ann's until it connects again.
        token = TokenFor("bob");
        Assert.Equal("ann", await hub.WhoAsync(CancellationToken.None));
        await hub.RestartAsync(CancellationToken.None);
        Assert.Equal("bob", await hub.WhoAsync(CancellationToken.None));
    }

    [Fact(Timeout = 30_000)]
    public async Task Without_A_Token_Connecting_Throws_With_Status_401()
    {
        await using var backend = await InlineBackend.HostAsync(Backend, listen: true);
        await using var facade = Connect(backend, () => null);
        var hub = InlineHubClient.Hub(facade, "Secret");

        HttpRequestException refused = await Assert.ThrowsAsync<HttpRequestException>(() => (Task)hub.StartAsync(CancellationToken.None));
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);

        // The first call connects, and fails the same way.
        HttpRequestException call = await Assert.ThrowsAsync<HttpRequestException>(() => (Task)hub.WhoAsync(CancellationToken.None));
        Assert.Equal(HttpStatusCode.Unauthorized, call.StatusCode);
    }

    [Fact(Timeout = 30_000)]
    public async Task A_Token_That_Is_No_Longer_Valid_Is_Refused_And_A_Valid_One_Connects_After_RestartAsync()
    {
        await using var backend = await InlineBackend.HostAsync(Backend, listen: true);
        var token = "not-a-token";
        await using var facade = Connect(backend, () => token);
        var hub = InlineHubClient.Hub(facade, "Secret");

        HttpRequestException refused = await Assert.ThrowsAsync<HttpRequestException>(() => (Task)hub.StartAsync(CancellationToken.None));
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.Equal("Unauthorized", await MeAsync(facade));

        token = TokenFor("ann");
        await hub.RestartAsync(CancellationToken.None);
        Assert.Equal("ann", await hub.WhoAsync(CancellationToken.None));
    }
}
