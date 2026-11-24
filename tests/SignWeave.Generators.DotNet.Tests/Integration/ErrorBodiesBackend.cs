using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace ErrorBodiesBackend;

// A real backend for the round-trip tests of #194 (ADR 0032): its errors are written outside the
// actions, by an exception middleware and by an authorization result handler, all with one body.
// It says so once, with response types among MVC's global filters. The tests host it and call
// it with the generated clients, and the file is embedded as a resource as well, so the clients
// are generated from this very source.

public sealed record ErrorInfo(string Code, string Message);

public sealed record Order(int Id);

public static class Startup
{
    public static IMvcBuilder AddBackend(IServiceCollection services)
    {
        services.AddAuthorization();
        services.AddSingleton<IAuthorizationMiddlewareResultHandler, ErrorInfoAuthorizationResults>();
        return services.AddControllers(options =>
        {
            options.Filters.Add(new ProducesResponseTypeAttribute<ErrorInfo>(StatusCodes.Status400BadRequest));
            options.Filters.Add(new ProducesResponseTypeAttribute<ErrorInfo>(StatusCodes.Status401Unauthorized));
            options.Filters.Add(new ProducesResponseTypeAttribute<ErrorInfo>(StatusCodes.Status403Forbidden));
            options.Filters.Add(new ProducesResponseTypeAttribute<ErrorInfo>(StatusCodes.Status500InternalServerError));
        });
    }

    public static void UseBackend(WebApplication app)
    {
        // Every exception of an action becomes an ErrorInfo: 400 for a bad argument, else 500.
        app.Use(async (context, next) =>
        {
            try
            {
                await next(context);
            }
            catch (ArgumentException e)
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                await context.Response.WriteAsJsonAsync(new ErrorInfo("invalid", e.Message));
            }
            catch (InvalidOperationException e)
            {
                context.Response.StatusCode = StatusCodes.Status500InternalServerError;
                await context.Response.WriteAsJsonAsync(new ErrorInfo("failed", e.Message));
            }
        });
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers();
    }
}

/// <summary>Writes the 401 and the 403 of the authorization middleware as an ErrorInfo.</summary>
public sealed class ErrorInfoAuthorizationResults : IAuthorizationMiddlewareResultHandler
{
    public async Task HandleAsync(RequestDelegate next, HttpContext context, AuthorizationPolicy policy, PolicyAuthorizationResult authorizeResult)
    {
        if (authorizeResult.Challenged)
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            await context.Response.WriteAsJsonAsync(new ErrorInfo("unauthenticated", "Sign in first."));
        }
        else if (authorizeResult.Forbidden)
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.WriteAsJsonAsync(new ErrorInfo("forbidden", "Not for you."));
        }
        else
        {
            await next(context);
        }
    }
}

[ApiController]
[Route("error-bodies/orders")]
public sealed class ErrorBodiesOrdersController : ControllerBase
{
    /// <summary>Declares no error itself; a negative id and the id 0 make it throw.</summary>
    [HttpGet("{id:int}")]
    public ActionResult<Order> Get(int id) => id switch
    {
        < 0 => throw new ArgumentException("An id is not negative."),
        0 => throw new InvalidOperationException("The store is down."),
        _ => new Order(id),
    };

    /// <summary>An action without a result.</summary>
    [HttpPost("touch")]
    public void Touch() { }

    [HttpGet("open")]
    [AllowAnonymous]
    public ActionResult<Order> Open() => new Order(1);

    [HttpGet("mine")]
    [Authorize]
    public ActionResult<Order> Mine() => new Order(2);

    [HttpDelete("{id:int}")]
    [Authorize(Roles = "admin")]
    public NoContent Delete(int id) => TypedResults.NoContent();

    /// <summary>Answers 401 itself, without a body, when the session is said to be expired.</summary>
    [HttpGet("session")]
    [Authorize]
    public Results<Ok<Order>, UnauthorizedHttpResult> Session(bool expired = false)
        => expired ? TypedResults.Unauthorized() : TypedResults.Ok(new Order(3));
}
