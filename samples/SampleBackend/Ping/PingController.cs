using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using SampleBackend.Models;

namespace SampleBackend.Ping;

[ApiController]
[Route("ping")]
public sealed class PingController : ControllerBase
{
    /// <summary>Returns a cross-project DTO to verify owned-assembly extraction.</summary>
    [HttpGet]
    public Ok<CrossProjectPing> Ping() => TypedResults.Ok(new CrossProjectPing("pong"));

    /// <summary>
    /// An absolute action route: the leading <c>/</c> replaces the controller's <c>ping</c> prefix,
    /// so this is served at <c>/ping-root</c>, not <c>/ping/ping-root</c>.
    /// </summary>
    [HttpGet("/ping-root")]
    public Ok<CrossProjectPing> PingRoot() => TypedResults.Ok(new CrossProjectPing("root"));
}
