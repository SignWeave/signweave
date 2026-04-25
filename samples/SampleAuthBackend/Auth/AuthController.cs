using Microsoft.AspNetCore.Mvc;

namespace SampleAuthBackend.Auth;

[ApiController]
[Route("auth")]
public sealed class AuthController : ControllerBase
{
    private readonly TokenIssuer _issuer;

    public AuthController(TokenIssuer issuer) => _issuer = issuer;

    [HttpPost("login")]
    public ActionResult<LoginResponse> Login([FromBody] LoginRequest request)
    {
        // Demo only: accept any non-empty username/password pair.
        if (string.IsNullOrWhiteSpace(request.Username) || string.IsNullOrWhiteSpace(request.Password))
            return BadRequest("Username and password are required.");

        var lifetime = TimeSpan.FromMinutes(10);
        var token = _issuer.Issue(request.Username, lifetime);
        return Ok(new LoginResponse(token, DateTimeOffset.UtcNow.Add(lifetime)));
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
