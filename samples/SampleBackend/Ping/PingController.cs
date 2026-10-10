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

    /// <summary>
    /// A bodyless single-response action: 204 for <c>known</c>, 404 otherwise. The generated
    /// TypeScript method must throw on the 404 rather than return as if it succeeded.
    /// </summary>
    [HttpDelete("{id}")]
    public IActionResult Forget(string id) => id == "known" ? NoContent() : NotFound();

    /// <summary>
    /// A catch-all placeholder: echoes the rest of the path. The client keeps the <c>/</c> between
    /// its segments and encodes each segment.
    /// </summary>
    [HttpGet("echo/{*rest}")]
    public Ok<CrossProjectPing> Echo(string rest) => TypedResults.Ok(new CrossProjectPing(rest));

    /// <summary>
    /// An optional placeholder: echoes its value, or <c>none</c> when the client leaves the segment out.
    /// </summary>
    [HttpGet("maybe/{id?}")]
    public Ok<CrossProjectPing> Maybe(string? id = null) => TypedResults.Ok(new CrossProjectPing(id ?? "none"));

    /// <summary>
    /// The same enum value in each wire form the server can produce (see <see cref="EnumWire"/>).
    /// An <c>ActionResult</c>, so the MVC formatter writes it with the <c>AddJsonOptions</c> settings.
    /// </summary>
    [HttpGet("enum-wire")]
    public ActionResult<EnumWire> EnumWire() => new EnumWire(Shipping.NextDay, Shipping.NextDay, Shipping.NextDay, Shipping.PickUp);
}
