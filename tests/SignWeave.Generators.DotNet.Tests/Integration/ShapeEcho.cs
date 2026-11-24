using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace ShapeEcho;

// A real controller for the tests of ADR 0033 (#199, #200): awkward types, each with an action
// that takes one and answers it as the serializer read it. The tests host it with each ignore
// condition, post JSON to it and compare what the server reads, writes and refuses with what the
// extracted model says about the same types. The file is embedded as a resource as well, so the
// model and the clients come from this very source.

// A getter-only member of a base that the derived type's constructor binds: the server reads it
// for a product, and would not for the base alone.
public abstract class Entity
{
    protected Entity(Guid id) => Id = id;

    public Guid Id { get; }
}

public sealed class Product : Entity
{
    public Product(Guid id, string name)
        : base(id)
        => Name = name;

    public string Name { get; }

    public string Display => Name + "!";
}

// The reverse: the base reads the member through its constructor, the derived type does not.
public class Tag
{
    public Tag(string label) => Label = label;

    public string Label { get; }
}

public sealed class FixedTag : Tag
{
    public FixedTag()
        : base("fixed")
    {
    }

    public int Weight { get; set; }
}

public sealed record Memo(string Name, string? Text);

public sealed class Tally
{
    public int Count { get; set; }

    public bool Flag { get; set; }

    public int? Limit { get; set; }

    public Guid Token { get; set; }

    public string? Note { get; set; }

    /// <summary>Left out as 0 under WhenWritingDefault, and read as 20 when the key is missing.</summary>
    public int Size { get; set; } = 20;
}

public sealed class Envelope<T>
{
    public required T Payload { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public T Extra { get; set; } = default!;
}

#nullable disable
// Nullable reference types switched off: nothing says whether a member can be null.
public sealed class Legacy
{
    public string Name { get; set; }

    public Legacy Next { get; set; }

    public int Number { get; set; }
}
#nullable restore

// Every way a backend says that a request needs the key, next to one that needs none.
public sealed class Strict
{
    public required string? Key { get; set; }

    [JsonRequired]
    public string? Code { get; set; }

    [Required]
    public string? Mark { get; set; }

    public string? Free { get; set; }
}

public sealed class Conditional
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? WhenNull { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int WhenDefault { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public string? Never { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenReading)]
    public string? NotRead { get; set; } = "initial";

    public string? Plain { get; set; }
}

[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(Circle), "circle")]
[JsonDerivedType(typeof(Square), "square")]
public abstract record Figure(string Label);

public sealed record Circle(string Label, double Radius, string? Hint) : Figure(Label)
{
    public double Area => 3 * Radius * Radius;
}

public sealed record Square(string Label, double Side) : Figure(Label);

public static class Startup
{
    /// <summary>The backend with one ignore condition in its options.</summary>
    public static IMvcBuilder Configure(IServiceCollection services, JsonIgnoreCondition condition)
        => services.AddControllers().AddJsonOptions(o => o.JsonSerializerOptions.DefaultIgnoreCondition = condition);
}

[ApiController]
[Route("shapes")]
public sealed class ShapesController : ControllerBase
{
    [HttpPost("product")] public Product Product(Product value) => value;

    [HttpPost("tag")] public Tag Tag(Tag value) => value;

    [HttpPost("fixed-tag")] public FixedTag FixedTag(FixedTag value) => value;

    [HttpPost("memo")] public Memo Memo(Memo value) => value;

    [HttpPost("tally")] public Tally Tally(Tally value) => value;

    [HttpPost("number")] public Envelope<int> Number(Envelope<int> value) => value;

    [HttpPost("text")] public Envelope<string> Text(Envelope<string> value) => value;

    [HttpPost("wrapped")] public Envelope<Memo> Wrapped(Envelope<Memo> value) => value;

    [HttpPost("legacy")] public Legacy Legacy(Legacy value) => value;

    [HttpPost("strict")] public Strict Strict(Strict value) => value;

    [HttpPost("conditional")] public Conditional Conditional(Conditional value) => value;

    [HttpPost("figure")] public Figure Figure(Figure value) => value;
}
