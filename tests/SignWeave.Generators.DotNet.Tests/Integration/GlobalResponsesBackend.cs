using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace GlobalResponsesBackend;

// A real backend for the tests of #194 (ADR 0032): one error body, declared once for the whole
// API as a global MVC filter. The tests host it to see what ApiExplorer reports for it, and the
// file is embedded as a resource as well, so SignWeave reads this very source.

public sealed record ErrorInfo(string Code, string Message);

public sealed record OwnError(int Reason);

public sealed record Order(int Id);

public static class Startup
{
    /// <summary>The backend's registration: every action answers 400, 401, 403 and 500 with an ErrorInfo.</summary>
    public static IMvcBuilder Configure(IServiceCollection services)
        => services.AddControllers(options =>
        {
            options.Filters.Add(new ProducesResponseTypeAttribute(typeof(ErrorInfo), 400));
            options.Filters.Add(new ProducesResponseTypeAttribute<ErrorInfo>(401));
            options.Filters.Add(new ProducesResponseTypeAttribute<ErrorInfo>(StatusCodes.Status403Forbidden));
            AddServerError(options);
        });

    private static void AddServerError(MvcOptions options)
        => options.Filters.Add(new ProducesResponseTypeAttribute(typeof(ErrorInfo), 500));
}

[ApiController]
[Route("global/orders")]
public sealed class GlobalOrdersController : ControllerBase
{
    /// <summary>Declares nothing itself.</summary>
    [HttpGet("{id:int}")]
    public ActionResult<Order> Get(int id) => new Order(id);

    /// <summary>Declares 400 itself, with an annotation.</summary>
    [HttpPost]
    [ProducesResponseType<OwnError>(400)]
    public ActionResult<Order> Create(Order order) => order;

    /// <summary>Declares 400 itself, in its return type.</summary>
    [HttpPut("{id}")]
    public Results<Ok<Order>, BadRequest<OwnError>> Replace(int id, Order order) => TypedResults.Ok(order);

    /// <summary>Requires a policy: the middleware answers 401 and 403 for it.</summary>
    [HttpDelete("{id:int}")]
    [Authorize(Policy = "admin")]
    public NoContent Delete(int id) => TypedResults.NoContent();

    /// <summary>Requires an authenticated caller only: 401, never 403.</summary>
    [HttpGet("mine")]
    [Authorize]
    public ActionResult<Order[]> Mine() => Array.Empty<Order>();
}
