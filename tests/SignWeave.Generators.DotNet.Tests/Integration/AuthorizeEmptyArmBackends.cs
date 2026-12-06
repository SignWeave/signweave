namespace SignWeave.Tests.Backends;

/// <summary>
/// #344: the empty 401 or 403 the authorization middleware answers for an operation under
/// <c>[Authorize]</c>, next to a body that an annotation or a result type of the backend's own
/// types for that status. Status code pages with <c>AddProblemDetails()</c> fill the middleware's
/// answer with a <c>ProblemDetails</c> where they run before it; the typed body, written by the
/// action, arrives as it is. The caller named in the query (<c>?caller=ann</c>) is authenticated,
/// with the roles in <c>roles</c>; without it nobody is, and the scheme answers its challenge and
/// its forbid empty, as a JWT bearer scheme does.
/// </summary>
internal static class AuthorizeEmptyArmBackends
{
    /// <summary>Status code pages that write ProblemDetails, registered before authentication and authorization.</summary>
    public const string PagesBefore = "services.AddProblemDetails();|app.UseStatusCodePages();|";

    /// <summary>The same, registered after them.</summary>
    public const string PagesAfter = "services.AddProblemDetails();||app.UseStatusCodePages();";

    /// <summary>Status code pages alone, before authorization: they write plain text.</summary>
    public const string PagesOnly = "|app.UseStatusCodePages();|";

    /// <summary>The ProblemDetails service alone: nothing fills an empty answer.</summary>
    public const string ProblemDetailsOnly = "services.AddProblemDetails();||";

    /// <summary>Neither.</summary>
    public const string Neither = "||";

    /// <summary>The backend with one of the set-ups above (what <c>Configure</c> adds, and what <c>Map</c> registers before and after authorization, split by <c>|</c>).</summary>
    public static string Kiosk(string setup)
    {
        var parts = setup.Split('|');
        return Source
            .Replace("/*CONFIGURE*/", parts[0], StringComparison.Ordinal)
            .Replace("/*BEFORE*/", parts[1], StringComparison.Ordinal)
            .Replace("/*AFTER*/", parts[2], StringComparison.Ordinal);
    }

    /// <summary>
    /// The same backend with a cookie scheme, which redirects its challenge and its forbid (#335),
    /// and an action that signs the caller in.
    /// </summary>
    public static string CookieKiosk(string setup)
        => Kiosk(setup).Replace(
            "services.AddAuthentication(CallerAuthentication.Scheme).AddScheme<AuthenticationSchemeOptions, CallerAuthentication>(CallerAuthentication.Scheme, null);",
            "services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie();",
            StringComparison.Ordinal) + """

            [ApiController, Route("gate"), AllowAnonymous]
            public sealed class GateController : ControllerBase
            {
                [HttpPost("enter")]
                public async Task<Ok> Enter(string caller)
                {
                    var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, caller)], CookieAuthenticationDefaults.AuthenticationScheme));
                    await HttpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, principal);
                    return TypedResults.Ok();
                }
            }
            """;

    private const string Source = """
        using System.Reflection;
        using System.Security.Claims;
        using System.Text.Encodings.Web;
        using System.Text.Json;
        using Microsoft.AspNetCore.Authentication;
        using Microsoft.AspNetCore.Authentication.Cookies;
        using Microsoft.AspNetCore.Authorization;
        using Microsoft.AspNetCore.Builder;
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Http.HttpResults;
        using Microsoft.AspNetCore.Http.Metadata;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.Extensions.DependencyInjection;
        using Microsoft.Extensions.Logging;
        using Microsoft.Extensions.Options;

        namespace Kiosk;

        public sealed record Lantern(int Id, string Name);

        // Not a ProblemDetails: every DenialProblem has its flavor.
        public sealed record DenialProblem(string Flavor, string Reason);

        // A ProblemDetails of the backend's own, with a member every one of it has.
        public sealed class RefusalProblem : ProblemDetails
        {
            public required string Flavor { get; init; }
        }

        // A result type of the backend's own that says its 401 (#333).
        public sealed class Denied(DenialProblem body) : IResult, IEndpointMetadataProvider
        {
            public Task ExecuteAsync(HttpContext httpContext)
            {
                httpContext.Response.StatusCode = 401;
                return httpContext.Response.WriteAsJsonAsync(body);
            }

            public static void PopulateMetadata(MethodInfo method, EndpointBuilder builder) =>
                builder.Metadata.Add(new ProducesResponseTypeMetadata(401, typeof(DenialProblem), ["application/json"]));
        }

        // The caller named in the query is authenticated; the challenge and the forbid are the
        // handler's own, which set the status and write nothing.
        public sealed class CallerAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
            : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
        {
            public const string Scheme = "Caller";

            protected override Task<AuthenticateResult> HandleAuthenticateAsync()
            {
                var caller = Request.Query["caller"].ToString();
                if (caller.Length == 0)
                    return Task.FromResult(AuthenticateResult.NoResult());
                var claims = new List<Claim> { new(ClaimTypes.Name, caller) };
                claims.AddRange(Request.Query["roles"].ToString().Split(',', StringSplitOptions.RemoveEmptyEntries).Select(role => new Claim(ClaimTypes.Role, role)));
                var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme));
                return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme)));
            }
        }

        public static class Startup
        {
            public static void Configure(IServiceCollection services)
            {
                services.AddControllers().AddJsonOptions(o => o.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase);
                services.AddAuthentication(CallerAuthentication.Scheme).AddScheme<AuthenticationSchemeOptions, CallerAuthentication>(CallerAuthentication.Scheme, null);
                services.AddAuthorization(o => o.AddPolicy("keeper", p => p.RequireRole("keeper")));
                /*CONFIGURE*/
            }

            public static void Map(WebApplication app)
            {
                /*BEFORE*/
                app.UseAuthentication();
                app.UseAuthorization();
                /*AFTER*/
            }
        }

        [ApiController, Route("vault"), Authorize]
        public sealed class VaultController : ControllerBase
        {
            internal static DenialProblem Denial() => new("sour", "No key");

            // The issue's action: the middleware's 401 next to the annotated body the action writes.
            [HttpGet("{id:int}")]
            [ProducesResponseType<DenialProblem>(401)]
            public Results<Ok<Lantern>, JsonHttpResult<DenialProblem>> Get(int id, string? caller)
                => id == 1 ? TypedResults.Json(Denial(), statusCode: 401) : TypedResults.Ok(new Lantern(id, "Lantern"));

            // A policy: the middleware's 403 for a caller without the role, next to the annotated body.
            [HttpPost("{id:int}/guard")]
            [Authorize(Policy = "keeper")]
            [ProducesResponseType<DenialProblem>(403)]
            public Results<Ok<Lantern>, JsonHttpResult<DenialProblem>> Guard(int id, string? caller, string? roles)
                => id == 1 ? TypedResults.Json(Denial(), statusCode: 403) : TypedResults.Ok(new Lantern(id, "Lantern"));

            // A ProblemDetails of the backend's own: not told apart from the pages' problem.
            [HttpGet("{id:int}/refuse")]
            [ProducesResponseType<RefusalProblem>(401)]
            public Results<Ok<Lantern>, JsonHttpResult<RefusalProblem>> Refuse(int id, string? caller)
                => id == 1 ? TypedResults.Json(new RefusalProblem { Flavor = "bitter", Detail = "Refused" }, statusCode: 401) : TypedResults.Ok(new Lantern(id, "Lantern"));

            // A result type of the backend's own that says its 401.
            [HttpPost("{id:int}/pass")]
            public Results<Ok<Lantern>, Denied> Pass(int id, string? caller)
                => id == 1 ? new Denied(Denial()) : TypedResults.Ok(new Lantern(id, "Lantern"));

            // Nothing types the 401.
            [HttpGet("{id:int}/plain")]
            public Ok<Lantern> Plain(int id, string? caller) => TypedResults.Ok(new Lantern(id, "Lantern"));
        }
        """;
}
