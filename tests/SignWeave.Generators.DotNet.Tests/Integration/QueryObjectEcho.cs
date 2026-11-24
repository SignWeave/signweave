using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.Extensions.DependencyInjection;

namespace QueryObjectEcho;

// A real controller for the tests of #29 (ADR 0031): actions that bind an object from the query
// with [FromQuery]. The tests host it, call it with hand-written queries and through generated
// clients, and every action answers what model binding gave it, one "Member=value" line per
// value that is not null. The file is embedded as a resource as well, so the clients are
// generated from this very source.

public enum SortOrder
{
    Ascending,
    Descending,

    [JsonStringEnumMemberName("as-is")]
    Unsorted,
}

public sealed class Sorting
{
    public string? Field { get; set; }

    public SortOrder? Order { get; set; }
}

public class Paging
{
    public int? Page { get; set; }

    public int? Size { get; set; }
}

/// <summary>Inherits its paging.</summary>
public sealed class PagedSearch : Paging
{
    public string? Text { get; set; }
}

public sealed class ItemFilter
{
    public string? Text { get; set; }

    public int Page { get; set; } = 1;

    public int? Size { get; set; }

    public SortOrder Order { get; set; }

    public bool? Archived { get; set; }

    public Guid? Owner { get; set; }

    public decimal? MinPrice { get; set; }

    public DateTime? Since { get; set; }

    public DateOnly? Day { get; init; }

    public List<string>? Tags { get; set; }

    public SortOrder[]? Orders { get; set; }

    public Sorting? Sort { get; set; }

    /// <summary>Its JSON wire name is neither its name nor its query key.</summary>
    [JsonPropertyName("created")]
    public DateTimeOffset? CreatedAfter { get; set; }

    [FromQuery(Name = "q")]
    public string? Search { get; set; }

    [BindProperty(Name = "max-price")]
    public decimal? MaxPrice { get; set; }

    [ModelBinder(Name = "ref")]
    public string? Reference { get; set; }

    /// <summary>Never read by the binder: no setter.</summary>
    public string? Computed => Text is null ? null : "computed from " + Text;

    /// <summary>No setter, but the binder adds to the collection it finds.</summary>
    public List<string> Marks { get; } = [];

    /// <summary>No setter, but the binder sets the members of the object it finds.</summary>
    public Sorting Fixed { get; } = new();

    /// <summary>Never read by the binder: the setter is not public.</summary>
    public string? Internal { get; private set; }

    /// <summary>Never read by the binder.</summary>
    [BindNever]
    public string? Secret { get; set; }

    /// <summary>A flat query cannot carry these.</summary>
    public List<Sorting>? Sorts { get; set; }

    public Dictionary<string, string>? Labels { get; set; }
}

/// <summary>Has a member with the name of the parameter that binds it.</summary>
public sealed class TermQuery
{
    public string? Term { get; set; }

    public int? Limit { get; set; }
}

/// <summary>A positional record; one parameter has an explicit name.</summary>
public sealed record DayRange([FromQuery(Name = "from")] DateOnly? Start, DateOnly? End, SortOrder Order = SortOrder.Ascending);

/// <summary>
/// A positional record with explicit names in every place they can stand. The binder creates
/// the record through its constructor and asks the parameters for their names, so a name on the
/// property alone is not a key. <c>Tag</c> is no parameter and is set through its setter.
/// </summary>
public sealed record PropertyNamed(
    [property: FromQuery(Name = "q")] string? Search,
    [FromQuery(Name = "p")][property: FromQuery(Name = "page")] int? Page = null)
{
    [FromQuery(Name = "t")]
    public string? Tag { get; init; }
}

/// <summary>
/// A positional record that also has a constructor without parameters. The binder uses that
/// one and sets the properties, so here the name on the property is the key.
/// </summary>
public sealed record SetterNamed([property: FromQuery(Name = "q")] string? Search, [FromQuery(Name = "p")] int? Page = null)
{
    public SetterNamed()
        : this((string?)null)
    {
    }
}

/// <summary>A struct: the binder cannot set the members of a copy.</summary>
public struct Point
{
    public int X { get; set; }

    public int Y { get; set; }
}

public sealed class Place
{
    public string? Name { get; set; }

    /// <summary>Never bound: a struct.</summary>
    public Point At { get; set; }

    public Point? Maybe { get; set; }

    /// <summary>One Base64 value, not a value per byte.</summary>
    public byte[]? Data { get; set; }

    /// <summary>Read from a header, not from the query.</summary>
    [FromHeader(Name = "X-Tenant")]
    public string? Tenant { get; set; }

    [FromRoute]
    public string? Region { get; set; }
}

/// <summary>Has a member the clients cannot send, which the binder reads all the same.</summary>
public sealed class Versioned
{
    public string? Name { get; set; }

    public Version? Version { get; set; }
}

public static class Startup
{
    /// <summary>The JSON options of the backend: enums as strings, in snake_case.</summary>
    public static IMvcBuilder Configure(IServiceCollection services)
        => services.AddControllers().AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower)));
}

[ApiController]
[Route("query")]
public sealed class QueryController : ControllerBase
{
    [HttpGet("items")]
    public ActionResult<string[]> Items([FromQuery] ItemFilter filter) => Echo.Of(("filter", filter));

    [HttpGet("optional")]
    public ActionResult<string[]> Optional([FromQuery] Paging? paging = null) => Echo.Of(("paging", paging));

    /// <summary>An explicit name on the parameter is the prefix of its keys.</summary>
    [HttpGet("named")]
    public ActionResult<string[]> Named([FromQuery(Name = "f")] Paging paging) => Echo.Of(("paging", paging));

    /// <summary>Two objects with the same keys.</summary>
    [HttpGet("two")]
    public ActionResult<string[]> Two([FromQuery] Paging first, [FromQuery] Paging second) => Echo.Of(("first", first), ("second", second));

    /// <summary>An object and a plain query parameter with the same key.</summary>
    [HttpGet("mixed")]
    public ActionResult<string[]> Mixed([FromQuery] Paging paging, [FromQuery] int? page = null, [FromQuery] string? text = null)
        => Echo.Of(("paging", paging), ("page", page), ("text", text));

    /// <summary>An object with a member that has the parameter's name.</summary>
    [HttpGet("self")]
    public ActionResult<string[]> Self([FromQuery] TermQuery term) => Echo.Of(("term", term));

    /// <summary>A parameter with the name of another object's member.</summary>
    [HttpGet("crossed")]
    public ActionResult<string[]> Crossed([FromQuery] TermQuery sort, [FromQuery] ItemFilter filter) => Echo.Of(("sort", sort), ("filter", filter));

    [HttpGet("range")]
    public ActionResult<string[]> Range([FromQuery] DayRange range) => Echo.Of(("range", range));

    [HttpGet("derived")]
    public ActionResult<string[]> Derived([FromQuery] PagedSearch search) => Echo.Of(("search", search));

    [HttpGet("{id}/items")]
    public ActionResult<string[]> WithPath(int id, [FromQuery] Paging paging, [FromQuery] SortOrder order) => Echo.Of(("id", id), ("paging", paging), ("order", order));

    [HttpGet("property-named")]
    public ActionResult<string[]> PropertyNamed([FromQuery] PropertyNamed named) => Echo.Of(("named", named));

    [HttpGet("setter-named")]
    public ActionResult<string[]> SetterNamed([FromQuery] SetterNamed named) => Echo.Of(("named", named));

    /// <summary>Members that are not query values: structs, and members with a source of their own.</summary>
    [HttpGet("places/{region}")]
    public ActionResult<string[]> Places(string region, [FromQuery] Place place) => Echo.Of(("region", region), ("place", place));

    /// <summary>A struct as the object itself: model binding fails.</summary>
    [HttpGet("point")]
    public ActionResult<string[]> AtPoint([FromQuery] Point point) => Echo.Of(("point", point));

    /// <summary>A member that is not sent has the key of a plain parameter.</summary>
    [HttpGet("versioned")]
    public ActionResult<string[]> Versions([FromQuery] Versioned item, [FromQuery] string? version = null) => Echo.Of(("item", item), ("version", version));

    /// <summary>A plain parameter whose explicit name is its key (#209): "Text" belongs to the object alone.</summary>
    [HttpGet("plain-named")]
    public ActionResult<string[]> PlainNamed([FromQuery] PagedSearch search, [FromQuery(Name = "q")] string? text = null)
        => Echo.Of(("search", search), ("text", text));

    /// <summary>Explicit names on a path parameter and on plain query parameters (#209).</summary>
    [HttpGet("orders/{id}/lines")]
    public ActionResult<string[]> Lines(
        [FromRoute(Name = "id")] int orderId,
        [FromQuery(Name = "q")] string term,
        [ModelBinder(Name = "n")] int? count = null,
        [FromQuery(Name = "tag")] string[]? tags = null,
        [FromHeader(Name = "X-Trace")] string? trace = null)
        => Echo.Of(("orderId", orderId), ("term", term), ("count", count), ("tags", tags), ("trace", trace));
}

// Where a parameter with an explicit name is read from (#209). The same actions twice: under
// [ApiController], which decides the source of a parameter by its own name, and in a plain
// controller, where the binder looks its name up in the route, then in the query.

[ApiController]
[Route("sources")]
public sealed class SourcesController : ControllerBase
{
    /// <summary>The explicit name is a placeholder, the parameter's own name is not.</summary>
    [HttpGet("a/{id}")]
    public ActionResult<string[]> A([ModelBinder(Name = "id")] int orderId) => Echo.Of(("orderId", orderId));

    /// <summary>The parameter's own name is a placeholder, the explicit name is not.</summary>
    [HttpGet("b/{id}")]
    public ActionResult<string[]> B([ModelBinder(Name = "x")] int id) => Echo.Of(("id", id));

    [HttpGet("c/{id}")]
    public ActionResult<string[]> C([FromRoute(Name = "id")] int orderId) => Echo.Of(("orderId", orderId));

    /// <summary>Read from the query under the name of a placeholder nothing else fills.</summary>
    [HttpGet("d/{id}")]
    public ActionResult<string[]> D([FromQuery(Name = "id")] int orderId) => Echo.Of(("orderId", orderId));

    /// <summary>Two parameters read one query key.</summary>
    [HttpGet("f")]
    public ActionResult<string[]> F([FromQuery(Name = "page")] int p, [FromQuery] int page) => Echo.Of(("p", p), ("page", page));

    /// <summary>Two parameters read one route value.</summary>
    [HttpGet("g/{id}")]
    public ActionResult<string[]> G([FromRoute(Name = "id")] int orderId, int id) => Echo.Of(("orderId", orderId), ("id", id));

    /// <summary>A key that is no identifier and needs escaping wherever it is written.</summary>
    [HttpGet("h")]
    public ActionResult<string[]> H([FromQuery(Name = "a\"b\\c d")] string? value = null) => Echo.Of(("value", value));
}

[Route("plain")]
public sealed class PlainSourcesController : ControllerBase
{
    [HttpGet("a/{id}")]
    public ActionResult<string[]> A([ModelBinder(Name = "id")] int orderId) => Echo.Of(("orderId", orderId));

    [HttpGet("b/{id}")]
    public ActionResult<string[]> B([ModelBinder(Name = "x")] int id) => Echo.Of(("id", id));

    [HttpGet("c/{id}")]
    public ActionResult<string[]> C([FromRoute(Name = "id")] int orderId) => Echo.Of(("orderId", orderId));

    [HttpGet("d/{id}")]
    public ActionResult<string[]> D([FromQuery(Name = "id")] int orderId) => Echo.Of(("orderId", orderId));

    /// <summary>No attribute at all: the route, then the query.</summary>
    [HttpGet("e/{id}")]
    public ActionResult<string[]> E(int id, int size) => Echo.Of(("id", id), ("size", size));
}

/// <summary>Writes what an action was given: one line per value that is not null.</summary>
public static class Echo
{
    public static string[] Of(params (string Name, object? Value)[] arguments)
    {
        var lines = new List<string>();
        foreach (var (name, value) in arguments)
            Add(lines, name, value);
        return lines.ToArray();
    }

    private static void Add(List<string> lines, string name, object? value)
    {
        switch (value)
        {
            case null:
                break;
            case string or bool or Enum or Guid or Version:
                lines.Add(name + "=" + value);
                break;
            case DateTime moment:
                lines.Add(name + "=" + moment.ToString("O", CultureInfo.InvariantCulture) + " " + moment.Kind);
                break;
            case IFormattable formattable:
                lines.Add(name + "=" + formattable.ToString(value is DateOnly or DateTimeOffset ? "O" : null, CultureInfo.InvariantCulture));
                break;
            case IDictionary dictionary:
                foreach (DictionaryEntry entry in dictionary)
                    Add(lines, name + "[" + entry.Key + "]", entry.Value);
                break;
            case IEnumerable items:
                foreach (var (item, index) in items.Cast<object?>().Select((item, index) => (item, index)))
                    Add(lines, name + "[" + index + "]", item);
                break;
            default:
                foreach (var property in value.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.Name != "EqualityContract"))
                    Add(lines, name + "." + property.Name, property.GetValue(value));
                break;
        }
    }
}
