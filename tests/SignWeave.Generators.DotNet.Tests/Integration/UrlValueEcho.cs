using System.Globalization;
using Microsoft.AspNetCore.Mvc;

namespace UrlValueEcho;

// A real controller for UrlValueRoundTripTests: the tests host it, generate a client from this
// very file (it is embedded as a resource), and call each action through the generated client.
// Every action answers the values model binding gave it, in a fixed form, so a test fails when
// the client writes a value into the URL in a form the server reads differently.

public enum Size
{
    Small,
    Large,
}

[Flags]
public enum Marks
{
    None = 0,
    Read = 1,
    Starred = 2,
}

public sealed record Note(string Text);

[ApiController]
[Route("echo")]
public sealed class EchoController : ControllerBase
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    [HttpGet("text/{p}")]
    public ActionResult<string[]> OfText(string p, [FromQuery] string q, [FromQuery] string? n = null, [FromQuery] string[]? list = null)
        => Classes(v => v, p, q, n, list);

    [HttpGet("flag/{p}")]
    public ActionResult<string[]> OfFlag(bool p, [FromQuery] bool q, [FromQuery] bool? n = null, [FromQuery] bool[]? list = null)
        => Structs(v => v ? "true" : "false", p, q, n, list);

    [HttpGet("int/{p}")]
    public ActionResult<string[]> OfInt(int p, [FromQuery] int q, [FromQuery] int? n = null, [FromQuery] int[]? list = null)
        => Structs(v => v.ToString(Invariant), p, q, n, list);

    [HttpGet("long/{p}")]
    public ActionResult<string[]> OfLong(long p, [FromQuery] long q, [FromQuery] long? n = null, [FromQuery] long[]? list = null)
        => Structs(v => v.ToString(Invariant), p, q, n, list);

    [HttpGet("double/{p}")]
    public ActionResult<string[]> OfDouble(double p, [FromQuery] double q, [FromQuery] double? n = null, [FromQuery] double[]? list = null)
        => Structs(v => v.ToString("R", Invariant), p, q, n, list);

    [HttpGet("decimal/{p}")]
    public ActionResult<string[]> OfDecimal(decimal p, [FromQuery] decimal q, [FromQuery] decimal? n = null, [FromQuery] decimal[]? list = null)
        => Structs(v => v.ToString(Invariant), p, q, n, list);

    [HttpGet("guid/{p}")]
    public ActionResult<string[]> OfGuid(Guid p, [FromQuery] Guid q, [FromQuery] Guid? n = null, [FromQuery] Guid[]? list = null)
        => Structs(v => v.ToString("D"), p, q, n, list);

    [HttpGet("size/{p}")]
    public ActionResult<string[]> OfSize(Size p, [FromQuery] Size q, [FromQuery] Size? n = null, [FromQuery] Size[]? list = null)
        => Structs(v => v.ToString(), p, q, n, list);

    // A constraint only a number satisfies: the member name does not match the route.
    [HttpGet("size-number/{p:int}/{n:range(0,1)?}")]
    public ActionResult<string[]> OfSizeNumber(Size p, Size? n = null) => new[] { p.ToString(), n?.ToString() ?? "none" };

    [HttpGet("marks/{p}")]
    public ActionResult<string[]> OfMarks(Marks p, [FromQuery] Marks q, [FromQuery] Marks? n = null, [FromQuery] Marks[]? list = null)
        => Structs(v => v.ToString(), p, q, n, list);

    [HttpGet("moment/{p}")]
    public ActionResult<string[]> OfMoment(DateTime p, [FromQuery] DateTime q, [FromQuery] DateTime? n = null, [FromQuery] DateTime[]? list = null)
        => Structs(v => v.ToString("O", Invariant) + " " + v.Kind, p, q, n, list);

    [HttpGet("instant/{p}")]
    public ActionResult<string[]> OfInstant(DateTimeOffset p, [FromQuery] DateTimeOffset q, [FromQuery] DateTimeOffset? n = null, [FromQuery] DateTimeOffset[]? list = null)
        => Structs(v => v.ToString("O", Invariant), p, q, n, list);

    [HttpGet("day/{p}")]
    public ActionResult<string[]> OfDay(DateOnly p, [FromQuery] DateOnly q, [FromQuery] DateOnly? n = null, [FromQuery] DateOnly[]? list = null)
        => Structs(v => v.ToString("O", Invariant), p, q, n, list);

    [HttpGet("time/{p}")]
    public ActionResult<string[]> OfTime(TimeOnly p, [FromQuery] TimeOnly q, [FromQuery] TimeOnly? n = null, [FromQuery] TimeOnly[]? list = null)
        => Structs(v => v.ToString("O", Invariant), p, q, n, list);

    [HttpGet("span/{p}")]
    public ActionResult<string[]> OfSpan(TimeSpan p, [FromQuery] TimeSpan q, [FromQuery] TimeSpan? n = null, [FromQuery] TimeSpan[]? list = null)
        => Structs(v => v.ToString("c", Invariant), p, q, n, list);

    [HttpGet("link/{p}")]
    public ActionResult<string[]> OfLink(Uri p, [FromQuery] Uri q, [FromQuery] Uri? n = null)
        => Classes(v => v.OriginalString, p, q, n, null);

    [HttpGet("bytes/{p}")]
    // [FromRoute] is needed here: [ApiController] takes a byte[] for a complex type and would
    // read it from the body, although its name is in the route.
    public ActionResult<string[]> OfBytes([FromRoute] byte[] p, [FromQuery] byte[] q, [FromQuery] byte[]? n = null)
        => Classes(Convert.ToHexString, p, q, n, null);

    // Parameters named like what a generated method declares itself, and C# keywords.
    [HttpGet("names/{path}")]
    public ActionResult<string[]> Names(
        string path,
        [FromQuery] string query,
        [FromQuery] string url,
        [FromQuery] string request,
        [FromQuery] string response,
        [FromQuery] string content,
        [FromQuery] string stream,
        [FromQuery] string ct,
        [FromQuery] string @event,
        [FromQuery] string @class,
        [FromQuery] string await)
        => new[] { path, query, url, request, response, content, stream, ct, @event, @class, await };

    [HttpPost("names")]
    public ActionResult<string[]> NamesWithBody(
        [FromQuery] string body,
        [FromQuery] string content,
        [FromQuery] string request,
        [FromQuery] string response,
        [FromBody] Note note)
        => new[] { body, content, request, response, note.Text };

    private static string[] Structs<T>(Func<T, string> text, T p, T q, T? n, T[]? list)
        where T : struct
        => [text(p), text(q), n is { } value ? text(value) : "none", .. (list ?? []).Select(text)];

    private static string[] Classes<T>(Func<T, string> text, T p, T q, T? n, T[]? list)
        where T : class
        => [text(p), text(q), n is null ? "none" : text(n), .. (list ?? []).Select(text)];
}
