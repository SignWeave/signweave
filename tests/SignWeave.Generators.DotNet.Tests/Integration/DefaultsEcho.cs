using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace DefaultsEcho;

// A real controller for the tests of #223: types whose members have defaults of every kind, as
// a query object and as a JSON body. Every action answers what the server has after binding, as
// JSON with the C# names (one string in an array, which MVC writes as JSON), so a test can compare what a client's call leads to with what a
// request without the key leads to. The file is embedded as a resource as well, so a client can
// be generated from this very source.

public enum Mood { Calm, Loud }

/// <summary>A positional record: its defaults are constants of its parameters.</summary>
public sealed record Filter(
    string Name,
    string? Text = null,
    int Page = 1,
    int? MaybeZero = 0,
    bool? MaybeFalse = false,
    string? Hint = "none",
    Mood Mood = Mood.Loud,
    Mood? MaybeMood = Mood.Loud);

/// <summary>A class with setters: its defaults are initializers, constant or not, and its constructor.</summary>
public sealed class Draft
{
    public Draft() => Made = "constructor";

    public string Title { get; set; } = "";

    public bool Pinned { get; set; }

    public List<string> Tags { get; set; } = [];

    public string? Note { get; set; }

    public int Size { get; set; } = 20;

    public int? Limit { get; set; } = 5;

    public DateTime? At { get; set; } = new DateTime(2000, 1, 2, 3, 4, 5, DateTimeKind.Utc);

    public string? Made { get; set; }
}

/// <summary>A member that must be given stands behind one that need not.</summary>
public sealed record Plain(string Name, string? Remark, int Count);

/// <summary>The same members, the one that need not be given last.</summary>
public sealed record Tail(string Name, int Count, string? Remark);

public record Entry(int Id, string? Remark = null);

/// <summary>A derived record: its base's parameters come first.</summary>
public sealed record Detail(int Id, string Name, string? Remark = null, int Level = 2) : Entry(Id, Remark);

/// <summary>Two members of one type next to each other, the first with a default.</summary>
public sealed class Pair
{
    public string? First { get; set; } = "first";

    public string Second { get; set; } = "";

    public string? Third { get; set; }
}

public static class Startup
{
    public static IMvcBuilder Configure(IServiceCollection services)
        => services.AddControllers().AddJsonOptions(o =>
        {
            // ignore-condition
            o.JsonSerializerOptions.PropertyNameCaseInsensitive = true;
        });
}

[ApiController]
[Route("defaults")]
public sealed class DefaultsController : ControllerBase
{
    // What the server has, whatever serializer options the backend runs with.
    private static string[] State(object value) => [JsonSerializer.Serialize(value, value.GetType())];

    [HttpGet("filter")]
    public ActionResult<string[]> FindFilter([FromQuery] Filter filter) => State(filter);

    [HttpPost("filter")]
    public ActionResult<string[]> SendFilter(Filter filter) => State(filter);

    [HttpGet("draft")]
    public ActionResult<string[]> FindDraft([FromQuery] Draft draft) => State(draft);

    [HttpPost("draft")]
    public ActionResult<string[]> SendDraft(Draft draft) => State(draft);

    [HttpPost("plain")]
    public ActionResult<string[]> SendPlain(Plain plain) => State(plain);

    [HttpPost("tail")]
    public ActionResult<string[]> SendTail(Tail tail) => State(tail);

    [HttpPost("detail")]
    public ActionResult<string[]> SendDetail(Detail detail) => State(detail);

    [HttpPost("pair")]
    public ActionResult<string[]> SendPair(Pair pair) => State(pair);

    /// <summary>The same records as the server writes them, so that the client reads them too.</summary>
    [HttpGet("echo")]
    public ActionResult<Filter> ReadFilter() => new Filter("n");

    [HttpGet("echo/draft")]
    public ActionResult<Draft> ReadDraft() => new Draft();

    [HttpGet("echo/plain")]
    public ActionResult<Plain> ReadPlain() => new Plain("n", null, 0);

    [HttpGet("echo/tail")]
    public ActionResult<Tail> ReadTail() => new Tail("n", 0, null);

    [HttpGet("echo/detail")]
    public ActionResult<Detail> ReadDetail() => new Detail(1, "n");

    [HttpGet("echo/pair")]
    public ActionResult<Pair> ReadPair() => new Pair();
}
