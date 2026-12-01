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

public sealed record Rejection(string Reason);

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
            options.Filters.Add(new ProducesResponseTypeAttribute<ErrorInfo>(StatusCodes.Status404NotFound));
            options.Filters.Add(new ProducesResponseTypeAttribute<ErrorInfo>(StatusCodes.Status500InternalServerError));
        });
    }

    public static void UseBackend(WebApplication app)
    {
        // Every exception of an action becomes an ErrorInfo: 400 for a bad argument, 404 for a
        // missing key, else 500.
        app.Use(async (context, next) =>
        {
            try
            {
                await next(context);
            }
            catch (TimeoutException)
            {
                // As a proxy in front of the backend might: the status without a body.
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
            }
            catch (KeyNotFoundException e)
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                await context.Response.WriteAsJsonAsync(new ErrorInfo("missing", e.Message));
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

    // #261: actions that declare an error status of their own, which the middleware answers
    // for the same operation with the global body. id 0 is the action's own error, a negative
    // id the middleware's.

    /// <summary>A text of its own for 400: MVC writes it as text or as a JSON string, as the request accepts.</summary>
    [HttpGet("{id:int}/label")]
    [ProducesResponseType<string>(StatusCodes.Status400BadRequest)]
    public ActionResult<Order> Label(int id)
    {
        if (id < 0)
            throw new ArgumentException("An id is not negative.");
        if (id == 0)
            return BadRequest("There is no order 0.");
        // A body that is neither form, as a proxy might answer (#269).
        if (id == 1)
            return BadRequest(new Dictionary<string, int> { ["detail"] = 1 });
        return new Order(id);
    }

    /// <summary>A text of its own for 400 as a typed result, which is always a JSON string.</summary>
    [HttpGet("{id:int}/note")]
    public Results<Ok<Order>, BadRequest<string>> Note(int id)
    {
        if (id == -2)
            throw new TimeoutException("Nothing came back.");
        if (id < 0)
            throw new ArgumentException("An id is not negative.");
        if (id == 0)
            return TypedResults.BadRequest("There is no order 0.");
        return TypedResults.Ok(new Order(id));
    }

    /// <summary>A problem of its own for 400.</summary>
    [HttpGet("{id:int}/check")]
    public Results<Ok<Order>, BadRequest<ProblemDetails>> Check(int id)
    {
        if (id < 0)
            throw new ArgumentException("An id is not negative.");
        if (id == 0)
            return TypedResults.BadRequest(new ProblemDetails { Title = "There is no order 0." });
        return TypedResults.Ok(new Order(id));
    }

    /// <summary>A 404 of its own without a body.</summary>
    [HttpGet("{id:int}/find")]
    public Results<Ok<Order>, NotFound> Find(int id)
    {
        if (id < 0)
            throw new KeyNotFoundException("An id is not negative.");
        if (id == 0)
            return TypedResults.NotFound();
        return TypedResults.Ok(new Order(id));
    }

    /// <summary>A 404 of its own that MVC fills with a ProblemDetails (the client error mapping of [ApiController]).</summary>
    [HttpGet("{id:int}/locate")]
    [ProducesResponseType<Order>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public IActionResult Locate(int id)
    {
        if (id < 0)
            throw new KeyNotFoundException("An id is not negative.");
        if (id == 0)
            return NotFound();
        // A body that is neither form, as a proxy might answer (#269).
        if (id == 1)
            return NotFound(new Dictionary<string, int> { ["detail"] = 1 });
        return Ok(new Order(id));
    }

    /// <summary>
    /// A 400 with three forms: a rejection of its own, the middleware's ErrorInfo, and the
    /// ValidationProblemDetails of [ApiController] for a body it cannot read.
    /// </summary>
    [HttpPost("{id:int}/rename")]
    [ProducesResponseType<Order>(StatusCodes.Status200OK)]
    [ProducesResponseType<Rejection>(StatusCodes.Status400BadRequest)]
    public IActionResult Rename(int id, Order order)
    {
        if (id < 0)
            throw new ArgumentException("An id is not negative.");
        if (id == 0)
            return BadRequest(new Rejection("taken"));
        return Ok(order);
    }

    /// <summary>A 404 of its own with the global body.</summary>
    [HttpGet("{id:int}/lookup")]
    public Results<Ok<Order>, NotFound<ErrorInfo>> Lookup(int id)
    {
        if (id < 0)
            throw new KeyNotFoundException("An id is not negative.");
        if (id == 0)
            return TypedResults.NotFound(new ErrorInfo("unknown", "There is no order 0."));
        return TypedResults.Ok(new Order(id));
    }
}
