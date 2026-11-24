using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace AppWideResponsesBackend;

// A real backend for the tests of #53 (ADR 0032): what a fallback policy, an authorization
// convention on MapControllers() and status code pages with ProblemDetails do to the responses
// of actions that declare none of it.
// - AppWideResponsesTests host the controller with one of these settings at a time and ask the
//   pipeline by hand.
// - The round-trip tests host it as Startup sets it up (a fallback policy, and status code pages
//   that write ProblemDetails) and call it with the generated clients. For those the file is
//   embedded as a resource as well, so the clients are generated from this very source.

public sealed record Order(int Id);

public static class Startup
{
    public static IMvcBuilder AddBackend(IServiceCollection services)
    {
        services.AddProblemDetails();
        services.AddAuthorization(options =>
            options.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
        return services.AddControllers();
    }

    public static void UseBackend(WebApplication app)
    {
        // Before the authorization middleware, so its 401 and 403 are filled as well.
        app.UseStatusCodePages();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers();
    }
}

[ApiController]
[Route("appwide")]
public sealed class AppWideController : ControllerBase
{
    /// <summary>No authorization metadata of its own.</summary>
    [HttpGet("plain")]
    public ActionResult<Order> Plain() => new Order(1);

    [HttpGet("open")]
    [AllowAnonymous]
    public ActionResult<Order> Open() => new Order(1);

    /// <summary>Answers 404 without a body.</summary>
    [HttpGet("missing")]
    public NotFound Missing() => TypedResults.NotFound();

    /// <summary>Answers 404 with a body of its own.</summary>
    [HttpGet("missing-with-body")]
    public NotFound<string> MissingWithBody() => TypedResults.NotFound("gone");

    [HttpGet("mine")]
    [Authorize]
    public ActionResult<Order> Mine() => new Order(1);

    [HttpGet("admin")]
    [Authorize(Roles = "admin")]
    public ActionResult<Order> Admin() => new Order(1);

    /// <summary>An order, or 404 without a body for an id that is not positive.</summary>
    [HttpGet("orders/{id:int}")]
    public Results<Ok<Order>, NotFound> Get(int id) => id > 0 ? TypedResults.Ok(new Order(id)) : TypedResults.NotFound();

    /// <summary>An action without a result.</summary>
    [HttpPost("touch")]
    public void Touch() { }
}
