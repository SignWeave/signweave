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
}
