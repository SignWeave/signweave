namespace SignWeave.Tests.Backends;

/// <summary>
/// #266: a backend that signs in with a password and authenticates with JWT bearer tokens it
/// issues itself, as an application with one client does: <c>POST session</c> and
/// <c>POST session/refresh</c> are anonymous and answer a wrong password or refresh token with a
/// 401 of their own; <c>GET notes/mine</c> requires an authenticated user, and the middleware's
/// 401 says why in a JSON body. Hosted by <c>InlineBackend</c>.
/// </summary>
internal static class SessionBackend
{
    public const string SigningKey = "a-signing-key-for-the-session-tests-that-is-long-enough-0123456789";

    private const string Template = """
        using System.Text;
        using Microsoft.AspNetCore.Authentication.JwtBearer;
        using Microsoft.AspNetCore.Authorization;
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Http.HttpResults;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.Extensions.DependencyInjection;
        using Microsoft.IdentityModel.JsonWebTokens;
        using Microsoft.IdentityModel.Tokens;

        namespace Backend;

        public static class Startup
        {
            public static readonly SymmetricSecurityKey Key = new(Encoding.UTF8.GetBytes("KEY"));

            public static void Configure(IServiceCollection services)
            {
                services.AddControllers();
                services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(o =>
                {
                    o.MapInboundClaims = false;
                    o.TokenValidationParameters = new TokenValidationParameters
                    {
                        ValidateIssuer = false,
                        ValidateAudience = false,
                        IssuerSigningKey = Key,
                        ClockSkew = TimeSpan.Zero,
                    };
                    o.Events = new JwtBearerEvents
                    {
                        // The middleware's 401 says why, as JSON.
                        OnChallenge = async ctx =>
                        {
                            ctx.HandleResponse();
                            ctx.Response.StatusCode = 401;
                            await ctx.Response.WriteAsJsonAsync(new Refusal(ctx.AuthenticateFailure is null ? "no token" : "invalid token"));
                        },
                        /*FAILED*/
                    };
                });
                services.AddAuthorization();
            }
        }

        public sealed record Credentials(string User, string Password);
        public sealed record Session(string AccessToken, string RefreshToken);
        public sealed record RefreshRequest(string RefreshToken);
        public sealed record Refusal(string Reason);

        public static class Tokens
        {
            public static string For(string user, int minutes = 5) => new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
            {
                Claims = new Dictionary<string, object> { ["sub"] = user },
                NotBefore = DateTime.UtcNow.AddMinutes(Math.Min(0, minutes) - 1),
                Expires = DateTime.UtcNow.AddMinutes(minutes),
                SigningCredentials = new SigningCredentials(Startup.Key, SecurityAlgorithms.HmacSha256),
            });

            public static Session Open(string user) => new(For(user), "refresh-" + user);
        }

        [ApiController, Route("session")]
        public sealed class SessionController : ControllerBase
        {
            [HttpPost]
            public Results<Ok<Session>, UnauthorizedHttpResult> Open(Credentials credentials)
                => credentials.Password == "secret" ? TypedResults.Ok(Tokens.Open(credentials.User)) : TypedResults.Unauthorized();

            [HttpPost("refresh")]
            public Results<Ok<Session>, UnauthorizedHttpResult> Refresh(RefreshRequest request)
                => request.RefreshToken.StartsWith("refresh-", StringComparison.Ordinal)
                    ? TypedResults.Ok(Tokens.Open(request.RefreshToken["refresh-".Length..]))
                    : TypedResults.Unauthorized();
        }

        [ApiController, Route("notes"), Authorize]
        public sealed class NotesController : ControllerBase
        {
            [HttpGet("mine"), ProducesResponseType<Refusal>(401)]
            public ActionResult<string> Mine() => User.FindFirst("sub")!.Value;
        }
        """;

    /// <summary>The backend.</summary>
    public static readonly string Source = Template.Replace("KEY", SigningKey, StringComparison.Ordinal);

    /// <summary>
    /// The backend with its authorization in a global <c>AuthorizeFilter</c> of MVC's options in
    /// place of <c>[Authorize]</c> on the notes, and <c>[AllowAnonymous]</c> on the session.
    /// </summary>
    public static readonly string WithGlobalAuthorizeFilter = Source
        .Replace("services.AddControllers();", "services.AddControllers(o => o.Filters.Add(new Microsoft.AspNetCore.Mvc.Authorization.AuthorizeFilter()));", StringComparison.Ordinal)
        .Replace("[ApiController, Route(\"notes\"), Authorize]", "[ApiController, Route(\"notes\")]", StringComparison.Ordinal)
        .Replace("[ApiController, Route(\"session\")]", "[ApiController, Route(\"session\"), AllowAnonymous]", StringComparison.Ordinal);

    /// <summary>
    /// The backend with its authorization in a fallback policy built in a local variable, which
    /// the generator cannot read (<c>SW2009</c>, #266), in place of <c>[Authorize]</c> on the notes,
    /// and <c>[AllowAnonymous]</c> on the session.
    /// </summary>
    public static readonly string WithUnreadableFallbackPolicy = Source
        .Replace(
            "services.AddAuthorization();",
            "var policy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build(); services.AddAuthorization(o => o.FallbackPolicy = policy);",
            StringComparison.Ordinal)
        .Replace("[ApiController, Route(\"notes\"), Authorize]", "[ApiController, Route(\"notes\")]", StringComparison.Ordinal)
        .Replace("[ApiController, Route(\"session\")]", "[ApiController, Route(\"session\"), AllowAnonymous]", StringComparison.Ordinal);

    /// <summary>
    /// The backend with a <c>JwtBearerEvents.OnAuthenticationFailed</c> that writes a 401 of its
    /// own, as some applications do to say that a token has expired.
    /// </summary>
    public static readonly string WithFailedAuthenticationWritten = Source.Replace(
        "/*FAILED*/",
        """
        OnAuthenticationFailed = async ctx =>
        {
            ctx.Response.StatusCode = 401;
            await ctx.Response.WriteAsJsonAsync(new Refusal("written by OnAuthenticationFailed"));
        },
        """,
        StringComparison.Ordinal);

    /// <summary>
    /// The backend with a <c>JwtBearerEvents.OnAuthenticationFailed</c> that only sets the status
    /// to 401, and writes nothing.
    /// </summary>
    public static readonly string WithFailedAuthenticationStatus = Source.Replace(
        "/*FAILED*/",
        """
        OnAuthenticationFailed = ctx =>
        {
            ctx.Response.StatusCode = 401;
            return Task.CompletedTask;
        },
        """,
        StringComparison.Ordinal);
}
