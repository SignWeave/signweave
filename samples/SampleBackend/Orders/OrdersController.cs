using Microsoft.AspNetCore.Mvc;
using SampleBackend.Common;
using SampleBackend.Tracking;

namespace SampleBackend.Orders;

[ApiController]
[Route("orders")]
public sealed class OrdersController : ControllerBase
{
    private readonly IOrderStore _store;
    private readonly IOrderLifecycleScheduler _scheduler;

    public OrdersController(IOrderStore store, IOrderLifecycleScheduler scheduler)
    {
        _store = store;
        _scheduler = scheduler;
    }

    [HttpGet]
    public async Task<ActionResult<Page<Order>>> List(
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
    public async Task<ActionResult<Order>> Get(Guid id, CancellationToken ct)
    {
        var order = await _store.GetAsync(id, ct);
        return order is null ? NotFound() : Ok(order);
    }

    [HttpPost]
    public async Task<ActionResult<Order>> Place([FromBody] PlaceOrderRequest request, CancellationToken ct)
    {
        try
        {
            var order = await _store.PlaceAsync(request, ct);
            _scheduler.Track(order.Id);
            return Ok(order);
        }
        catch (OrderValidationException ex)
        {
            return BadRequest(ex.Message);
        }
    }

    [HttpPost("{id:guid}/cancel")]
    public async Task<ActionResult<Order>> Cancel(Guid id, [FromBody] CancelOrderRequest request, CancellationToken ct)
    {
        var current = await _store.GetAsync(id, ct);
        if (current is null)
            return NotFound();

        if (!OrderTransitions.CanCancel(current.Status))
            return BadRequest($"Cannot cancel an order in status '{current.Status}'.");

        var updated = await _store.UpdateStatusAsync(id, OrderStatus.Cancelled, ct);
        return Ok(updated);
    }
}
