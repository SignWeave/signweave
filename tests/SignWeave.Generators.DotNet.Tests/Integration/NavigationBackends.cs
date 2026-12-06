namespace SignWeave.Tests.Backends;

/// <summary>
/// #335: a backend with the cookie scheme whose actions answer with a redirect, a challenge, a
/// sign-in or a sign-out, for the round trips of the .NET and the TypeScript client.
/// </summary>
internal static class NavigationBackends
{
    /// <summary>A lobby under <c>[ApiController]</c>, and a front controller without it.</summary>
    public const string Lobby = """
        using System.Security.Claims;
        using Microsoft.AspNetCore.Authentication;
        using Microsoft.AspNetCore.Authentication.Cookies;
        using Microsoft.AspNetCore.Authorization;
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Http.HttpResults;
        using Microsoft.AspNetCore.Mvc;

        namespace Backend;

        public sealed record Lantern(int Id, string Name);

        public static class Startup
        {
            public static void Configure(Microsoft.Extensions.DependencyInjection.IServiceCollection services)
            {
                Microsoft.Extensions.DependencyInjection.MvcServiceCollectionExtensions.AddControllers(services);
                Microsoft.Extensions.DependencyInjection.CookieExtensions.AddCookie(
                    Microsoft.Extensions.DependencyInjection.AuthenticationServiceCollectionExtensions.AddAuthentication(services, CookieAuthenticationDefaults.AuthenticationScheme));
            }
        }

        [ApiController, Route("api/lobby")]
        public class LobbyController : ControllerBase
        {
            private static ClaimsPrincipal Guest(string name)
                => new(new ClaimsIdentity([new Claim(ClaimTypes.Name, name)], CookieAuthenticationDefaults.AuthenticationScheme));

            // A sign-in without a redirect URI: 200 with Set-Cookie.
            [HttpPost("enter")]
            public SignInHttpResult Enter([FromQuery] string name) => TypedResults.SignIn(Guest(name));

            // A sign-in that redirects: a client that follows gets what the target answers.
            [HttpPost("enter-and-see")]
            public SignInHttpResult EnterAndSee([FromQuery] string name)
                => TypedResults.SignIn(Guest(name), new AuthenticationProperties { RedirectUri = "/api/lobby/who" });

            // A sign-out without a redirect URI: 200 with a Set-Cookie that clears the cookie.
            [HttpPost("leave")]
            public SignOutHttpResult Leave() => TypedResults.SignOut();

            [HttpGet("who"), Authorize]
            public ActionResult<Lantern> Who() => new Lantern(1, User.Identity!.Name!);

            // A challenge on an API endpoint: 401 with Location (.NET 10).
            [HttpGet("handoff"), ProducesResponseType(302)]
            public Results<ChallengeHttpResult, NotFound> Handoff() => TypedResults.Challenge();

            // A redirect: a client that follows gets what the target answers.
            [HttpGet("onward")]
            public RedirectHttpResult Onward() => TypedResults.Redirect("/api/lobby/landing");

            [HttpGet("landing")]
            public ActionResult<Lantern> Landing() => new Lantern(2, "lit");
        }

        // Without [ApiController], a challenge redirects to the login page, which this backend has not.
        [Route("front")]
        public class FrontController : ControllerBase
        {
            [HttpGet("handoff"), ProducesResponseType(302)]
            public Results<ChallengeHttpResult, NotFound> Handoff() => TypedResults.Challenge();
        }
        """;
}
