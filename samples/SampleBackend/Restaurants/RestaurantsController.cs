using Microsoft.AspNetCore.Mvc;

namespace SampleBackend.Restaurants;

[ApiController]
[Route("restaurants")]
public sealed class RestaurantsController : ControllerBase
{
    private readonly IRestaurantStore _store;

    public RestaurantsController(IRestaurantStore store) => _store = store;

    [HttpGet]
    public async Task<ActionResult<Common.Page<RestaurantSummary>>> List(
        [FromQuery] int pageSize = 20,
        [FromQuery] string? cursor = null,
        CancellationToken ct = default)
    {
        if (pageSize is < 1 or > 100)
            return BadRequest("pageSize must be between 1 and 100.");

        var page = await _store.ListAsync(pageSize, cursor, ct);
        return Ok(page);
    }

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<RestaurantDetails>> Get(Guid id, CancellationToken ct)
    {
        var details = await _store.GetAsync(id, ct);
        return details is null ? NotFound() : Ok(details);
    }
}
