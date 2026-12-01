using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;

namespace SampleAuthBackend.Auth;

[ApiController]
[Route("auth")]
public sealed class AuthController : ControllerBase
{
    /// <summary>The password of the sample's demo user, a local demo value (see samples/frontends/README.md).</summary>
    public const string DemoPassword = "demo";

    private readonly TokenIssuer _issuer;

    public AuthController(TokenIssuer issuer) => _issuer = issuer;

    /// <summary>
    /// Signs in. Anonymous: a wrong password is this action's own 401, which the client hands to the
    /// caller, not a session that has ended.
    /// </summary>
    [HttpPost("login")]
    public Results<Ok<LoginResponse>, UnauthorizedHttpResult> Login([FromBody] LoginRequest request)
    {
        // Demo only: any user name with the demo password.
        if (string.IsNullOrWhiteSpace(request.Username) || request.Password != DemoPassword)
            return TypedResults.Unauthorized();

        var lifetime = TimeSpan.FromMinutes(10);
        var token = _issuer.Issue(request.Username, lifetime);
        return TypedResults.Ok(new LoginResponse(token, DateTimeOffset.UtcNow.Add(lifetime)));
    }

    [HttpPost("expire")]
    [Microsoft.AspNetCore.Authorization.Authorize]
    public IActionResult Expire()
    {
        // Demo helper: this endpoint just exists to demonstrate that auth IS being checked
        // (call this with a missing/invalid token to see 401). It doesn't actually invalidate
        // the JWT — JWTs can't be revoked server-side without a deny-list. The frontend
        // simulates expiration by clearing its local token store.
        return Ok();
    }
}
