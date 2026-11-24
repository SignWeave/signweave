using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace EnumValueEcho;

// A real controller for the tests of #163: an enum whose JSON wire names differ from its member
// names by more than case. The tests host it and call it with the values a client writes into a
// path, a query and a form. Every action answers the member names model binding gave it. The
// file is embedded as a resource as well, so a client can be generated from this very source.

public enum Delivery
{
    Standard,
    NextDay,

    [JsonStringEnumMemberName("pick-up")]
    PickUp,
}

public static class Startup
{
    /// <summary>The JSON options of the backend: enums as strings, in snake_case.</summary>
    public static IMvcBuilder Configure(IServiceCollection services)
        => services.AddControllers().AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower)));
}

[ApiController]
[Route("deliveries")]
public sealed class DeliveriesController : ControllerBase
{
    /// <summary>The value as the server writes it into JSON: its wire name.</summary>
    [HttpGet("wire/{kind}")]
    public ActionResult<Delivery> Wire(Delivery kind) => kind;

    [HttpGet("by/{kind}")]
    public ActionResult<string[]> ByPath(Delivery kind) => new[] { kind.ToString() };

    [HttpGet("letters/{kind:alpha}")]
    public ActionResult<string[]> ByConstrainedPath(Delivery kind) => new[] { kind.ToString() };

    /// <summary>A constraint only a number satisfies: the member name does not match the route.</summary>
    [HttpGet("number/{kind:int}")]
    public ActionResult<string[]> ByNumber(Delivery kind) => new[] { kind.ToString() };

    [HttpGet("ranged/{kind:range(0,2)?}")]
    public ActionResult<string[]> ByRange(Delivery? kind = null) => new[] { kind?.ToString() ?? "none" };

    [HttpGet]
    public ActionResult<string[]> ByQuery([FromQuery] Delivery kind, [FromQuery] Delivery? other = null, [FromQuery] Delivery[]? list = null)
        => new[] { kind.ToString(), other?.ToString() ?? "none" }.Concat((list ?? []).Select(v => v.ToString())).ToArray();

    [HttpPost("form")]
    public ActionResult<string[]> ByForm([FromForm] Delivery kind, [FromForm] Delivery[]? list = null)
        => new[] { kind.ToString() }.Concat((list ?? []).Select(v => v.ToString())).ToArray();
}
