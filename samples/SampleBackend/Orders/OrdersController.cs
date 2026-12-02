using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;
using SampleBackend.Common;
using SampleBackend.Tracking;

namespace SampleBackend.Orders;

[ApiController]
[Route("orders")]
public sealed class OrdersController : ControllerBase
{
    private readonly IOrderStore _store;
    private readonly IOrderLifecycleScheduler _scheduler;
    private readonly IHubContext<OrderTrackingHub, IOrderTrackingClient> _hub;
    private readonly TimeProvider _clock;

    public OrdersController(
        IOrderStore store,
        IOrderLifecycleScheduler scheduler,
        IHubContext<OrderTrackingHub, IOrderTrackingClient> hub,
        TimeProvider clock)
    {
        _store = store;
        _scheduler = scheduler;
        _hub = hub;
        _clock = clock;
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

    /// <summary>
    /// The order's status as server-sent events: the current one, then each change, until the
    /// order is delivered or cancelled. The generated clients cannot read a stream, but they
    /// give its URL, for an EventSource or SseParser.
    /// </summary>
    [HttpGet("{id:guid}/events")]
    [Produces("text/event-stream")]
    public async Task Events(Guid id, CancellationToken ct)
    {
        if (await _store.GetAsync(id, ct) is null)
        {
            Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        Response.ContentType = "text/event-stream";
        var json = HttpContext.RequestServices.GetRequiredService<IOptions<JsonOptions>>().Value.JsonSerializerOptions;
        OrderStatus? sent = null;
        try
        {
            while (await _store.GetAsync(id, ct) is { } order)
            {
                if (order.Status != sent)
                {
                    sent = order.Status;
                    await Response.WriteAsync($"data: {JsonSerializer.Serialize(order.Status, json)}\n\n", ct);
                    await Response.Body.FlushAsync(ct);
                }
                if (order.Status is OrderStatus.Delivered or OrderStatus.Cancelled)
                    return;
                await Task.Delay(TimeSpan.FromMilliseconds(500), _clock, ct);
            }
        }
        catch (OperationCanceledException)
        {
            // The client went.
        }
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
        if (updated is null)
            return NotFound();

        await _hub.Clients
            .Group(OrderTrackingHub.GroupName(id.ToString()))
            .OrderCancelled(id.ToString(), request.Reason, _clock.GetUtcNow());

        return Ok(updated);
    }
}
