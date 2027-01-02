namespace SignWeave.Tests.Backends;

/// <summary>
/// The sources of the backends that tests host with <see cref="InlineBackend"/> and generate both
/// client families from. Every action answers a JSON array with one string that says which
/// action ran and what it was given.
/// </summary>
internal static class InlineBackends
{
    /// <summary>
    /// #311: enums at every place model binding reads them, under a <c>JsonStringEnumConverter</c>
    /// with a naming policy: a member with <c>[EnumMember]</c>, which System.Text.Json does not
    /// read, one with <c>[JsonStringEnumMemberName]</c>, names the policy changes, a <c>[Flags]</c>
    /// enum, and an enum whose own type converter reads only <c>L</c> and <c>D</c>.
    /// </summary>
    public const string EnumBinding = """
        using System.ComponentModel;
        using System.Globalization;
        using System.Runtime.Serialization;
        using System.Text.Json;
        using System.Text.Json.Serialization;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.Extensions.DependencyInjection;

        namespace Backend;

        public enum Level { [EnumMember(Value = "lo")] Low = 1, High = 2 }
        public enum Speed { [JsonStringEnumMemberName("x-fast")] Fast, Slow }
        public enum Kind { NextDay, PickUp }
        [Flags] public enum Access { None = 0, Read = 1, Write = 2 }
        public sealed class ShadeConverter : EnumConverter
        {
            public ShadeConverter() : base(typeof(Shade)) { }
            public override object? ConvertFrom(ITypeDescriptorContext? context, CultureInfo? culture, object value)
                => value switch { "L" => Shade.Light, "D" => Shade.Dark, _ => throw new FormatException() };
        }
        [TypeConverter(typeof(ShadeConverter))] public enum Shade { Light, Dark }

        public sealed class All
        {
            public Level L { get; set; }
            public Speed S { get; set; }
            public Kind K { get; set; }
            public Access A { get; set; }
            public override string ToString() => $"{L} {S} {K} {A}";
        }
        public sealed class Box { public All In { get; set; } = new(); public int N { get; set; } public override string ToString() => $"{In} {N}"; }
        public sealed class Shaded { public Shade H { get; set; } public List<Shade>? Hs { get; set; } }

        public static class Startup
        {
            public static void Configure(IServiceCollection services)
                => services.AddControllers().AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.KebabCaseLower)));
        }

        [ApiController, Route("api/e")]
        public class EController : ControllerBase
        {
            [HttpGet("all")] public All Get() => new() { L = Level.Low, S = Speed.Fast, K = Kind.NextDay, A = Access.Read | Access.Write };
            [HttpGet("q")] public string[] Q([FromQuery] Level l, [FromQuery] Speed s, [FromQuery] Kind k, [FromQuery] Access a) => [$"{l} {s} {k} {a}"];
            [HttpGet("o")] public string[] O([FromQuery] All o) => [o.ToString()];
            [HttpGet("qn")] public string[] QN([FromQuery] Box b) => [b.ToString()];
            [HttpGet("r/{l}/{s}/{k}/{a}")] public string[] R(Level l, Speed s, Kind k, Access a) => [$"{l} {s} {k} {a}"];
            [HttpGet("h")] public string[] H([FromHeader] Level l, [FromHeader] Speed s, [FromHeader] Kind k, [FromHeader] Access a) => [$"{l} {s} {k} {a}"];
            [HttpGet("list")] public string[] L([FromQuery] List<Speed> s, [FromQuery] List<Kind> k) => [$"{string.Join(",", s)} {string.Join(",", k)}"];
            [HttpGet("dict")] public string[] D([FromQuery] Dictionary<Speed, Kind> m) => [string.Join(",", m.Select(e => $"{e.Key}={e.Value}"))];
            [HttpPost("f")] public string[] F([FromForm] Level l, [FromForm] Speed s, [FromForm] Kind k, [FromForm] Access a) => [$"{l} {s} {k} {a}"];
            [HttpPost("fo")] public string[] FO([FromForm] All o) => [o.ToString()];
            [HttpPost("fn")] public string[] FN([FromForm] Box b) => [b.ToString()];
            [HttpPost("fd")] public string[] FD([FromForm] Dictionary<Speed, Kind> m) => [string.Join(",", m.Select(e => $"{e.Key}={e.Value}"))];
            [HttpGet("shade")] public string[] QShade([FromQuery] Shade h) => [$"{h}"];
            [HttpPost("shade")] public string[] FShade([FromForm] Shaded s) => [$"{s.H}"];
        }
        """;

    /// <summary>
    /// #311: an enum whose member names differ only in case. Model binding reads a name without
    /// regard to case and takes the first match, so the clients send the number. The JSON names
    /// stay apart: a string converter without a naming policy. Each action answers the number
    /// and the name it got.
    /// </summary>
    public const string CaseNames = """
        using System.Globalization;
        using System.Text.Json.Serialization;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.Extensions.DependencyInjection;

        namespace Backend;

        public enum Cs { Mode = 0, mode = 1, MODE = 2 }
        [Flags] public enum Fc { None = 0, Read = 1, read = 2, Write = 4 }
        public sealed class Inner { public Cs V { get; set; } }
        public sealed class Holder
        {
            public Cs V { get; set; }
            public Cs? N { get; set; }
            public Inner In { get; set; } = new();
            public List<Cs> L { get; set; } = [];
            public Fc F { get; set; }
        }

        public static class Startup
        {
            public static void Configure(IServiceCollection services)
                => services.AddControllers().AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
        }

        [ApiController, Route("api/cs")]
        public class CsController : ControllerBase
        {
            private static string S(Cs v) => ((int)v).ToString(CultureInfo.InvariantCulture) + ":" + v;
            private static string S(Cs? v) => v is null ? "null" : S(v.Value);
            private static string S(Fc v) => ((int)v).ToString(CultureInfo.InvariantCulture);
            private static string S(Holder h) => $"{S(h.V)} {S(h.N)} {S(h.In.V)} [{string.Join(",", h.L.Select(S))}] {S(h.F)}";
            [HttpGet("r/{v}")] public string[] R(Cs v) => [S(v)];
            [HttpGet("a/{v:alpha}")] public string[] A(Cs v) => [S(v)];
            [HttpGet("q")] public string[] Q([FromQuery] Cs v, [FromQuery] Cs? n, [FromQuery] Fc f) => [$"{S(v)} {S(n)} {S(f)}"];
            [HttpGet("h")] public string[] H([FromHeader(Name = "X-V")] Cs v) => [S(v)];
            [HttpGet("o")] public string[] O([FromQuery] Holder o) => [S(o)];
            [HttpGet("d")] public string[] D([FromQuery] Dictionary<Cs, Cs> m) => [string.Join(",", m.Select(p => S(p.Key) + "=" + S(p.Value)))];
            [HttpPost("f")] public string[] F([FromForm] Holder o) => [S(o)];
            [HttpPost("fd")] public string[] FD([FromForm] Dictionary<Cs, Cs> m) => [string.Join(",", m.Select(p => S(p.Key) + "=" + S(p.Value)))];
            [HttpPost("b")] public Holder B([FromBody] Holder o) => o;
        }
        """;

    /// <summary>#47: actions and routes a controller has from its base classes.</summary>
    public const string Inheritance = """
        using Microsoft.AspNetCore.Mvc;

        namespace Backend;

        public record Item(int Id);

        [ApiController, Route("api/base")]
        public abstract class BaseController : ControllerBase
        {
            [HttpGet("ping")] public string[] Ping() => [GetType().Name + ".Ping"];
            [HttpGet("virt")] public virtual string[] Virt() => ["Base.Virt"];
            [HttpGet("re")] public virtual string[] Re() => ["Base.Re"];
            [HttpGet("abs")] public abstract string[] Abs();
            [HttpGet("helper"), NonAction] public string[] Helper() => ["Base.Helper"];
            [HttpGet("non"), NonAction] public virtual string[] Non() => ["Base.Non"];
            [HttpGet("gen")] public string[] Gen<T>() => ["Base.Gen"];
            [HttpGet("stat")] public static string[] Stat() => ["Base.Stat"];
        }

        // No [Route] of its own: the one of the base class.
        public class PlainController : BaseController
        {
            public override string[] Virt() => ["Plain.Virt"];
            [HttpGet("re2")] public override string[] Re() => ["Plain.Re"];
            public override string[] Abs() => ["Plain.Abs"];
            [HttpGet("non")] public override string[] Non() => ["Plain.Non"];
        }

        [Route("api/own")]
        public class OwnController : BaseController
        {
            public override string[] Abs() => ["Own.Abs"];
        }

        [Route("api/two"), Route("api/deux")]
        public class TwoController : BaseController
        {
            public override string[] Abs() => ["Two.Abs"];
        }

        [Route("api/mid")]
        public abstract class MidController : BaseController
        {
        }

        public class LeafController : MidController
        {
            public override string[] Abs() => ["Leaf.Abs"];
        }

        // A generic base class that is not abstract: no controller itself.
        public class CrudController<T> : ControllerBase
        {
            [HttpGet("{id}")] public string[] Get(int id) => [$"{GetType().Name}.Get<{typeof(T).Name}> {id}"];
            [HttpPost] public string[] Create(T item) => [$"{GetType().Name}.Create {item}"];
        }

        [ApiController, Route("api/items")]
        public class ItemsController : CrudController<Item>
        {
        }
        """;

    /// <summary>#227: the routes of an action with <c>[Route]</c>, several route attributes, or no HTTP method.</summary>
    public const string ActionRoutes = """
        using Microsoft.AspNetCore.Mvc;

        namespace Backend;

        [ApiController, Route("api/r")]
        public class RoutesController : ControllerBase
        {
            // [Route] gives the template, the attribute without one the HTTP method.
            [HttpGet, Route("first")] public string[] First() => ["First"];
            [HttpGet, Route("second")] public string[] Second() => ["Second"];
            [HttpGet, Route("item/{id}")] public string[] Item(int id) => [$"Item {id}"];

            // Absolute templates replace the controller's.
            [HttpGet, Route("/abs")] public string[] Absolute() => ["Absolute"];
            [HttpGet, Route("~/tilde")] public string[] Tilde() => ["Tilde"];

            // Several routes.
            [HttpPost, Route("one"), Route("two")] public string[] Twice() => ["Twice"];
            [HttpGet("a"), HttpGet("b")] public string[] Both() => ["Both"];
            [HttpGet("tpl"), Route("extra")] public string[] Templated() => ["Templated"];

            // Several HTTP methods.
            [HttpGet, HttpPost, Route("verbs")] public string[] Verbs() => ["Verbs"];
            [HttpGet("g"), HttpPost("p")] public string[] Split() => ["Split"];
            [AcceptVerbs("PUT", "PATCH", Route = "accept")] public string[] Accept() => ["Accept"];
            [AcceptVerbs("DELETE"), Route("accepted")] public string[] Accepted() => ["Accepted"];

            // No HTTP method.
            [Route("plain")] public string[] NoVerb() => ["NoVerb"];
            public string[] Bare() => ["Bare"];
        }
        """;

    /// <summary>#47: the attributes an override has from the action it overrides.</summary>
    public const string InheritedAttributes = """
        using Microsoft.AspNetCore.Authorization;
        using Microsoft.AspNetCore.Mvc;

        namespace Backend;

        public class Filter
        {
            public int Page { get; set; }
        }

        public record Item(int Id);

        [ApiController, Route("api")]
        public abstract class BaseController : ControllerBase
        {
            [HttpPost("q")] public virtual string[] Query([FromQuery] Filter filter) => [$"Base.Query {filter.Page}"];
            [HttpPost("named/{id}")] public virtual string[] Named([FromRoute(Name = "id")] int key, [FromQuery(Name = "p")] int page) => [$"Base.Named {key} {page}"];
            [HttpGet("secret"), Authorize] public virtual string[] Secret() => ["Base.Secret"];
            [HttpGet("open"), AllowAnonymous] public virtual string[] Open() => ["Base.Open"];
            [HttpGet("doc"), ProducesResponseType(typeof(Item), 404)] public virtual ActionResult<string[]> Doc() => new[] { "Base.Doc" };
        }

        // The overrides declare no attribute: what the base declares applies to them.
        [Authorize]
        public class PlainController : BaseController
        {
            public override string[] Query(Filter filter) => [$"Plain.Query {filter.Page}"];
            public override string[] Named(int key, int page) => [$"Plain.Named {key} {page}"];
            public override string[] Secret() => ["Plain.Secret"];
            public override string[] Open() => ["Plain.Open"];
            public override ActionResult<string[]> Doc() => new[] { "Plain.Doc" };
        }
        """;

    /// <summary>#58: overloaded actions, those MVC routes and those it cannot tell apart.</summary>
    public const string Overloads = """
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Http.HttpResults;
        using Microsoft.AspNetCore.Mvc;
        using SignWeave;

        namespace Backend;

        public record Item(int Id);

        [ApiController, Route("api/items")]
        public class ItemsController : ControllerBase
        {
            // Told apart by the route.
            [HttpGet] public string[] Get() => ["Get()"];
            [HttpGet("{id:int}")] public string[] Get(int id) => [$"Get({id})"];
            [HttpGet("newest"), ClientRename("Newest")] public string[] Get(bool newest) => [$"Get(newest: {newest})"];

            // Told apart by the HTTP method.
            [HttpPut("{id}")] public string[] Update(int id, Item body) => [$"Update(put {id}, {body.Id})"];
            [HttpPatch("{id}")] public string[] Update(int id, Item body, bool dryRun) => [$"Update(patch {id}, {body.Id}, {dryRun})"];

            // Not told apart: the same template, and templates that match the same paths.
            [HttpGet("same")] public string[] Same() => ["Same()"];
            [HttpGet("same")] public string[] Same(int x) => [$"Same({x})"];
            [HttpGet("by/{id}")] public string[] By(int id) => [$"By(id: {id})"];
            [HttpGet("BY/{name}")] public string[] By(string name) => [$"By(name: {name})"];

            // Told apart by the content type of the request.
            [HttpPost("typed"), Consumes("application/json")] public string[] Typed(Item body) => [$"Typed(json {body.Id})"];
            [HttpPost("typed"), Consumes("text/plain")] public string[] Typed() => ["Typed(text)"];
            [HttpPost("mixed"), Consumes("text/plain")] public string[] Mixed() => ["Mixed(text)"];
            [HttpPost("mixed")] public string[] Mixed(Item body) => [$"Mixed(any {body.Id})"];
        }

        [ApiController, Route("api/orders")]
        public class OrdersController : ControllerBase
        {
            // Several statuses each: the .NET client has a result type per operation.
            [HttpGet] public Results<Ok<string[]>, NotFound> Find() => TypedResults.Ok<string[]>(["Find()"]);
            [HttpGet("{id}")] public Results<Ok<string[]>, NotFound> Find(int id) => TypedResults.Ok<string[]>([$"Find({id})"]);
        }

        [ApiController, Route("api/search")]
        public class SearchController : ControllerBase
        {
            // The same parameters for a client: the cancellation token is the server's.
            [HttpGet("fast")] public string[] Query(string q) => [$"Query(fast {q})"];
            [HttpGet("slow")] public Task<string[]> Query(string q, CancellationToken ct) => Task.FromResult<string[]>([$"Query(slow {q})"]);

            // Told apart by a constraint.
            [HttpGet("find/{id:int}")] public string[] Find(int id) => [$"Find(int {id})"];
            [HttpGet("find/{id:alpha}")] public string[] Find(string id) => [$"Find(alpha {id})"];

            // Overloads whose name ends with "Async".
            [HttpGet("load")] public Task<string[]> LoadAsync() => Task.FromResult<string[]>(["LoadAsync()"]);
            [HttpGet("load/{id}")] public Task<string[]> LoadAsync(int id) => Task.FromResult<string[]>([$"LoadAsync({id})"]);
        }

        [ApiController, Route("api/base")]
        public abstract class BaseController : ControllerBase
        {
            [HttpGet("hide")] public string[] Hide() => ["Base.Hide"];
        }

        // An action that hides one of the base class: both are routed, under one name.
        public class PlainController : BaseController
        {
            [HttpGet("hide2")] public new string[] Hide() => ["Plain.Hide"];
        }
        """;

    /// <summary>#57: the route tokens <c>[controller]</c>, <c>[action]</c> and <c>[area]</c>.</summary>
    public const string RouteTokens = """
        using Microsoft.AspNetCore.Mvc;

        namespace Backend;

        [ApiController, Route("api/[controller]/[action]")]
        public class ReportsController : ControllerBase
        {
            [HttpGet] public string[] Daily() => ["Daily"];
            [HttpGet("{id}")] public string[] Weekly(int id) => [$"Weekly {id}"];
            [HttpGet] public Task<string[]> MonthlyAsync() => Task.FromResult<string[]>(["MonthlyAsync"]);
            [HttpGet, ActionName("yearly")] public string[] Annual() => ["Annual"];
            [HttpGet, ActionName("NamedAsync")] public string[] Named() => ["Named"];
            [HttpGet("/abs/[controller]/[action]")] public string[] Absolute() => ["Absolute"];
        }

        [ApiController, Area("admin"), Route("[area]/[controller]")]
        public class UsersController : ControllerBase
        {
            [HttpGet] public string[] List() => ["List"];
            [HttpGet("[action]/{id}")] public string[] Details(int id) => [$"Details {id}"];
            [HttpGet("[[x]]/[Action]")] public string[] Lit() => ["Lit"];
            [HttpGet("over"), Area("other")] public string[] Over() => ["Over"];
        }

        [Area("base")]
        public abstract class AreaController : ControllerBase
        {
        }

        [ApiController, Route("[Area]/[Controller]")]
        public class TagsController : AreaController
        {
            [HttpGet] public string[] All() => ["All"];
            [HttpGet("re/{id:regex(^[[a-c]]+$)}")] public string[] Re(string id) => [$"Re {id}"];
        }

        [ApiController, Route("api/[controller]")]
        public class lowerCONTROLLER : ControllerBase
        {
            [HttpGet] public string[] All() => ["lower"];
        }
        """;

    /// <summary>
    /// #172: types the framework reads from one text with the backend's own code, and a model
    /// binder of the backend's own. Part of <see cref="InferredBinding"/> and of the facts about it.
    /// </summary>
    public const string BindingTypes = """
        public record Item(int Id);

        public enum Kind
        {
            One,
            Two,
        }

        // Read from one text: a TryParse method.
        public class Tag
        {
            public string Text = "";

            public static bool TryParse(string? text, out Tag tag)
            {
                tag = new Tag { Text = text ?? "" };
                return true;
            }
        }

        // IParsable<T>, implemented explicitly: no public method says so.
        public class Code : IParsable<Code>
        {
            public string Text = "";

            static Code IParsable<Code>.Parse(string s, IFormatProvider? provider) => new() { Text = s };

            static bool IParsable<Code>.TryParse(string? s, IFormatProvider? provider, out Code result)
            {
                result = new() { Text = s ?? "" };
                return true;
            }
        }

        // A type converter.
        [System.ComponentModel.TypeConverter(typeof(ColourConverter))]
        public class Colour
        {
            public string Text = "";
        }

        public class ColourConverter : System.ComponentModel.TypeConverter
        {
            public override bool CanConvertFrom(System.ComponentModel.ITypeDescriptorContext? context, Type sourceType) => sourceType == typeof(string);

            public override object? ConvertFrom(System.ComponentModel.ITypeDescriptorContext? context, System.Globalization.CultureInfo? culture, object value)
                => new Colour { Text = (string)value };
        }

        // A model binder of the backend's own: the value under the parameter's name, in upper case.
        public class UpperBinder : Microsoft.AspNetCore.Mvc.ModelBinding.IModelBinder
        {
            public Task BindModelAsync(Microsoft.AspNetCore.Mvc.ModelBinding.ModelBindingContext context)
            {
                var text = (context.ValueProvider.GetValue(context.ModelName).FirstValue ?? "nothing").ToUpperInvariant();
                var model = Activator.CreateInstance(context.ModelType)!;
                context.ModelType.GetField("Text")!.SetValue(model, text);
                context.Result = Microsoft.AspNetCore.Mvc.ModelBinding.ModelBindingResult.Success(model);
                return Task.CompletedTask;
            }
        }

        public class Label
        {
            public string Text = "";
        }

        [ModelBinder(typeof(UpperBinder))]
        public class Marked
        {
            public string Text = "";
        }

        """;

    /// <summary>#172: actions with the parameters of <see cref="BindingTypes"/>, none of which names a source.</summary>
    public const string TextActions = """
            // Read from one text: the route when the name is there, else the query.
            [HttpGet("tag/{tag}")] public string[] ByTag(Tag tag) => [$"ByTag {tag.Text}"];
            [HttpPost("tag")] public string[] PostTag(Tag tag) => [$"PostTag {tag.Text}"];
            [HttpGet("code/{code}")] public string[] ByCode(Code code) => [$"ByCode {code.Text}"];
            [HttpPost("code")] public string[] PostCode(Code code) => [$"PostCode {code.Text}"];
            [HttpGet("colour/{colour}")] public string[] ByColour(Colour colour) => [$"ByColour {colour.Text}"];
            [HttpPost("colour")] public string[] PostColour(Colour colour) => [$"PostColour {colour.Text}"];

            // A model binder of its own: the binder is the source, never the body.
            [HttpPost("label/{label}")] public string[] ByLabel([ModelBinder(typeof(UpperBinder))] Label label) => [$"ByLabel {label.Text}"];
            [HttpPost("label")] public string[] PostLabel([ModelBinder(typeof(UpperBinder))] Label label) => [$"PostLabel {label.Text}"];
            [HttpPost("marked")] public string[] PostMarked(Marked marked) => [$"PostMarked {marked.Text}"];

        """;

    /// <summary>#172: where <c>[ApiController]</c> reads a parameter from that names no source.</summary>
    public const string InferredBinding = """
        using Microsoft.AspNetCore.Mvc;

        namespace Backend;

        """ + BindingTypes + """
        [ApiController, Route("api")]
        public class ThingsController : ControllerBase
        {
            // A complex type whose name is in the route.
            [HttpPut("blobs/{data}")] public string[] Put(byte[] data) => [$"Put {data.Length} bytes"];
            [HttpPost("named/{item}")] public string[] Named(Item item) => [$"Named {item.Id}"];

            // A complex type on a method that usually has no body.
            [HttpGet("search")] public string[] Search(Item item) => [$"Search {item.Id}"];
            [HttpGet("many")] public string[] Many(int[] ids) => [$"Many {string.Join("+", ids)}"];
            [HttpGet("explicit")] public string[] Explicit([FromBody] Item item) => [$"Explicit {item.Id}"];
            [HttpDelete("gone")] public string[] Gone(Item item) => [$"Gone {item.Id}"];

            // Next to a value from the route.
            [HttpPost("save/{id}")] public string[] Save(int id, Item item) => [$"Save {id} {item.Id}"];

            // A type the framework converts from a string: the route, else the query.
            [HttpGet("kind/{kind}")] public string[] ByKind(Kind kind) => [$"ByKind {kind}"];
            [HttpPost("kind")] public string[] PostKind(Kind kind) => [$"PostKind {kind}"];

        """ + TextActions + """
        }
        """;

    /// <summary>#177: optional and default-valued placeholders, and where the route matches without them.</summary>
    public const string OptionalPlaceholders = """
        using Microsoft.AspNetCore.Mvc;

        namespace Backend;

        [ApiController, Route("o")]
        public class FilesController : ControllerBase
        {
            // An optional placeholder behind a dot: left out together with the dot, wherever it stands.
            [HttpGet("files/{name}.{ext?}")] public string[] File(string name, string? ext = null) => [$"File {name} {ext ?? "-"}"];
            [HttpGet("docs/{name}.{ext?}/meta")] public string[] Meta(string name, string? ext = null) => [$"Meta {name} {ext ?? "-"}"];
            [HttpGet("parts/{a}.{b}.{c?}")] public string[] Parts(string a, string b, string? c = null) => [$"Parts {a} {b} {c ?? "-"}"];

            // A default value behind a dot: the route needs the value.
            [HttpGet("typed/{name}.{ext=txt}")] public string[] Typed(string name, string? ext = null) => [$"Typed {name} {ext ?? "-"}"];

            // Not the end of the path: the route needs the segment.
            [HttpGet("mid/{x?}/tail")] public string[] Mid(string? x = null) => [$"Mid {x ?? "-"}"];
            [HttpGet("def/{x=1}/tail")] public string[] Def(int x = 1) => [$"Def {x}"];

            // The end of the path: left out without a value.
            [HttpGet("two/{a?}/{b?}")] public string[] Two(string? a = null, string? b = null) => [$"Two {a ?? "-"} {b ?? "-"}"];
            [HttpGet("last/{x=7}")] public string[] Last(int x = 1) => [$"Last {x}"];

            // An optional placeholder for a parameter that is none.
            [HttpGet("int/{id?}")] public string[] Int(int id) => [$"Int {id}"];
            [HttpGet("str/{id?}")] public string[] Str(string id) => [$"Str {id}"];

            // A placeholder the action has no parameter for: it reads the route value itself, or not at all.
            [HttpGet("fmt/{id}.{format?}")] public string[] Fmt(int id) => [$"Fmt {id} {RouteData.Values["format"] ?? "-"}"];
            [HttpGet("paged/{id}/{page?}")] public string[] Paged(int id) => [$"Paged {id} {RouteData.Values["page"] ?? "-"}"];
            [HttpGet("sized/{id}/{size=10}")] public string[] Sized(int id) => [$"Sized {id} {RouteData.Values["size"]}"];
            [HttpGet("lang/{culture}/hello")] public string[] Lang() => [$"Lang {RouteData.Values["culture"]}"];
        }
        """;

    /// <summary>#205: actions whose return type is a concrete MVC result class.</summary>
    public const string ResultClasses = """
        using Microsoft.AspNetCore.Mvc;

        namespace Backend;

        public record Item(int Id);

        [ApiController, Route("api/results")]
        public class ResultsController : ControllerBase
        {
            // A fixed status and no value.
            [HttpGet("ok")] public OkResult Ok() => base.Ok();
            [HttpDelete("gone")] public NoContentResult Gone() => NoContent();
            [HttpGet("empty")] public EmptyResult Empty() => new();
            [HttpGet("missing"), ProducesResponseType<Item>(200)] public NotFoundResult Missing() => NotFound();
            [HttpGet("conflict"), ProducesResponseType<Item>(200)] public async Task<ConflictResult> Conflict() { await Task.Yield(); return base.Conflict(); }

            // A value that is only known at run time.
            [HttpGet("item")] public OkObjectResult Item() => base.Ok(new Item(1));
            [HttpPost("made"), ProducesResponseType<string[]>(201)] public CreatedResult Made() => Created("/api/results/item", new[] { "Made" });
            [HttpGet("json")] public JsonResult Json() => new(new Item(3));
            [HttpGet("object")] public ObjectResult Object() => new(new Item(4)) { StatusCode = 202 };
            [HttpGet("missing-item"), ProducesResponseType<Item>(200)] public NotFoundObjectResult MissingItem() => NotFound(new Item(5));

            // An error status as the only answer (#241), e.g. of a placeholder.
            [HttpGet("removed")] public NotFoundResult Removed() => NotFound();
            [HttpGet("refused")] public async Task<UnprocessableEntityResult> Refused() { await Task.Yield(); return UnprocessableEntity(); }
            // An error status with a value only the action's code knows: the body is unknown, not absent.
            [HttpGet("bad")] public BadRequestObjectResult Bad() => BadRequest("x");
            [HttpGet("taken")] public ConflictObjectResult Taken() => Conflict(new Item(6));
        }

        [Route("plain/results")]
        public class PlainResultsController : ControllerBase
        {
            [HttpGet("missing"), ProducesResponseType<Item>(200)] public NotFoundResult Missing() => NotFound();
            [HttpDelete("gone")] public NoContentResult Gone() => NoContent();
            [HttpGet("removed")] public NotFoundResult Removed() => NotFound();
        }
        """;

    /// <summary>
    /// #214: the actions of <see cref="ModelValidation"/>, for a controller with and one without
    /// <c>[ApiController]</c>. Each has one kind of parameter, to find out which of them the
    /// framework answers with its automatic 400.
    /// </summary>
    public const string ValidatedActions = """
            // Nothing a request could get wrong.
            [HttpGet("none")] public string[] None() => ["None"];
            [HttpGet("token")] public string[] Token(CancellationToken token) => ["Token"];
            [HttpGet("text")] public string[] Text(string? q) => [$"Text {q ?? "-"}"];
            [HttpGet("defaulted")] public string[] Defaulted(string q = "x") => [$"Defaulted {q}"];
            [HttpGet("typed/{id:int}")] public string[] Typed(int id) => [$"Typed {id}"];
            [HttpGet("texts")] public string[] Texts([FromQuery] string[] tags) => [$"Texts {tags.Length}"];

            // A body.
            [HttpPost("body")] public string[] Body(Item item) => [$"Body {item.Id}"];
            [HttpPost("optional-body")] public string[] OptionalBody(Item? item = null) => [$"OptionalBody {item?.Id.ToString() ?? "-"}"];

            // A value the framework converts from text.
            [HttpGet("number")] public string[] Number(int n) => [$"Number {n}"];
            [HttpGet("maybe")] public string[] Maybe(int? n) => [$"Maybe {n?.ToString() ?? "-"}"];
            [HttpGet("flag")] public string[] Flag(bool on) => [$"Flag {on}"];
            [HttpGet("kind")] public string[] OfKind(Kind kind) => [$"OfKind {kind}"];
            [HttpGet("at/{id}")] public string[] At(int id) => [$"At {id}"];
            [HttpGet("key/{id}")] public string[] Key(Guid id) => [$"Key {id}"];
            [HttpGet("small/{id:int}")] public string[] Small(byte id) => [$"Small {id}"];
            [HttpGet("numbers")] public string[] Numbers([FromQuery] int[] ids) => [$"Numbers {ids.Length}"];
            [HttpGet("header")] public string[] Header([FromHeader] int version) => [$"Header {version}"];
            [HttpGet("parsed")] public string[] Parsed(Even even) => [$"Parsed {even.Value}"];

            // A text that has to be there.
            [HttpGet("needed")] public string[] Needed(string q) => [$"Needed {q}"];
            [HttpGet("needed-header")] public string[] NeededHeader([FromHeader] string token) => [$"NeededHeader {token}"];
            [HttpGet("rest/{**path}")] public string[] Rest(string path) => [$"Rest {path}"];
            [HttpGet("named/{name}")] public string[] Named(string name) => [$"Named {name}"];

            // A query object.
            [HttpGet("filter")] public string[] Filtered([FromQuery] Filter filter) => [$"Filtered {filter.Page}"];

            // A form.
            [HttpPost("upload")] public string[] Upload(IFormFile file) => [$"Upload {file.Length}"];

            // A validation attribute.
            [HttpGet("ranged")] public string[] Ranged([System.ComponentModel.DataAnnotations.Range(1, 5)] int n) => [$"Ranged {n}"];
            [HttpGet("short")] public string[] Short([System.ComponentModel.DataAnnotations.StringLength(2)] string? q) => [$"Short {q ?? "-"}"];
            [HttpGet("short/{name}")] public string[] ShortName([System.ComponentModel.DataAnnotations.MaxLength(2)] string name) => [$"ShortName {name}"];
            [HttpGet("bound")] public string[] Bound([Microsoft.AspNetCore.Mvc.ModelBinding.BindRequired] int n) => [$"Bound {n}"];
        """;

    /// <summary>The types of <see cref="ValidatedActions"/>.</summary>
    public const string ValidatedTypes = """
        public record Item(int Id);

        public enum Kind
        {
            One,
            Two,
        }

        public class Filter
        {
            public int Page { get; set; }
        }

        // Read from one text by the backend's own code, which refuses an odd number.
        public record Even(int Value)
        {
            public static bool TryParse(string? text, out Even even)
            {
                even = new Even(0);
                if (!int.TryParse(text, out var value) || value % 2 != 0)
                    return false;
                even = new Even(value);
                return true;
            }
        }
        """;

    /// <summary>#214: what <c>[ApiController]</c> answers with its automatic 400 for.</summary>
    public const string ModelValidation = """
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Mvc;

        namespace Backend;

        """ + ValidatedTypes + """

        [ApiController, Route("api")]
        public class CheckedController : ControllerBase
        {
        """ + ValidatedActions + """

            // The action answers 400 itself.
            [HttpPost("own")] public Microsoft.AspNetCore.Http.HttpResults.Results<Microsoft.AspNetCore.Http.HttpResults.Ok<string[]>, Microsoft.AspNetCore.Http.HttpResults.BadRequest<Item>> Own(Item item)
                => item.Id == 0 ? TypedResults.BadRequest(item) : TypedResults.Ok(new[] { $"Own {item.Id}" });
        }

        [Route("plain")]
        public class UncheckedController : ControllerBase
        {
        """ + ValidatedActions + """
        }
        """;

    /// <summary>
    /// #119: authorization from attributes that are no <c>AuthorizeAttribute</c>: one that only
    /// carries requirements (<c>IAuthorizationRequirementData</c>), and ones that implement
    /// <c>IAuthorizeData</c> themselves.
    /// </summary>
    public const string RequirementData = """
        using Microsoft.AspNetCore.Authorization;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.Extensions.DependencyInjection;

        namespace Backend;

        // Carries its requirement itself: no policy, no IAuthorizeData.
        [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true)]
        public sealed class RequirePermissionAttribute(string permission) : Attribute, IAuthorizationRequirementData, IAuthorizationRequirement
        {
            public string Permission { get; } = permission;

            public IEnumerable<IAuthorizationRequirement> GetRequirements()
            {
                yield return this;
            }
        }

        public sealed class PermissionHandler : AuthorizationHandler<RequirePermissionAttribute>
        {
            protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, RequirePermissionAttribute requirement)
            {
                if (context.User.IsInRole(requirement.Permission))
                    context.Succeed(requirement);
                return Task.CompletedTask;
            }
        }

        // IAuthorizeData without AuthorizeAttribute: a role, and nothing but "authenticated".
        public sealed class StaffOnlyAttribute : Attribute, IAuthorizeData
        {
            public string? Policy { get; set; }
            public string? Roles { get; set; } = "staff";
            public string? AuthenticationSchemes { get; set; }
        }

        public sealed class SignedInAttribute : Attribute, IAuthorizeData
        {
            public string? Policy { get; set; }
            public string? Roles { get; set; }
            public string? AuthenticationSchemes { get; set; }
        }

        public static class Startup
        {
            public static void Configure(IServiceCollection services)
                => services.AddSingleton<IAuthorizationHandler, PermissionHandler>();
        }

        [ApiController, Route("api")]
        public class GuardedController : ControllerBase
        {
            [HttpGet("perm"), RequirePermission("writer")] public string[] Perm() => ["Perm"];
            [HttpGet("staff"), StaffOnly] public string[] Staff() => ["Staff"];
            [HttpGet("signed"), SignedIn] public string[] Signed() => ["Signed"];
            [HttpGet("open"), RequirePermission("writer"), AllowAnonymous] public string[] Open() => ["Open"];
            [HttpGet("free")] public string[] Free() => ["Free"];
        }

        [ApiController, Route("api/whole"), RequirePermission("writer")]
        public class WholeController : ControllerBase
        {
            [HttpGet("inherited")] public string[] Inherited() => ["Inherited"];
            [HttpGet("open"), AllowAnonymous] public string[] Open() => ["Open"];
        }
        """;

    /// <summary>
    /// Review of #214: one action per feature whose own tests switch the validation arm off (a
    /// form upload, a query object, URL values, an enum behind a route constraint), for round
    /// trips with the default configuration.
    /// </summary>
    public const string DefaultShapes = """
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Mvc;

        namespace Backend;

        public enum Colour
        {
            Red,
            Green,
        }

        public class Paging
        {
            public int Page { get; set; } = 1;
            public string? Text { get; set; }
        }

        [ApiController, Route("d")]
        public class MixedController : ControllerBase
        {
            // A form: validated, so the result has the 400 arm.
            [HttpPost("upload")] public string[] Upload(IFormFile file, [FromForm] string? title) => [$"Upload {file.FileName} {file.Length} {title ?? "-"}"];

            // A query object: validated as well.
            [HttpGet("search")] public string[] Search([FromQuery] Paging paging) => [$"Search {paging.Page} {paging.Text ?? "-"}"];

            // Values that are only converted from text: the method returns its value.
            [HttpGet("values/{id}/{at}")] public string[] Values(int id, DateOnly at, Guid key, bool flag = false) => [$"Values {id} {at:O} {key} {flag}"];
            [HttpGet("colour/{colour:alpha}")] public string[] ByColour(Colour colour) => [$"ByColour {colour}"];
        }
        """;

    /// <summary>#234: an enum of every underlying type, with the largest and smallest members each can have.</summary>
    public const string WideEnums = """
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.Extensions.DependencyInjection;

        namespace Backend;

        // The registration the extractor reads the JSON options from: the framework's defaults.
        public static class Startup
        {
            public static void Configure(IServiceCollection services) => services.AddControllers();
        }

        public enum Tiny : byte { None = 0, Max = 255 }
        public enum Signed : sbyte { Min = -128, Max = 127 }
        public enum Small : short { Min = -32768, Max = 32767 }
        public enum Word : ushort { None = 0, Max = 65535 }
        public enum Plain { Min = -2147483648, Max = 2147483647 }
        public enum Wide : uint { None = 0, Max = 4294967295 }
        public enum Big : long { Min = -9223372036854775808, Zero = 0, Safe = 9007199254740991, Odd = 9007199254740993, Max = 9223372036854775807 }
        public enum Huge : ulong { None = 0, Middle = 9223372036854775808, Max = 18446744073709551615 }
        // A long whose members are all numbers JavaScript has exactly.
        public enum Exact : long { Lowest = -9007199254740991, Zero = 0, Highest = 9007199254740991 }
        // Written as a string: every member has its name in every client.
        [System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter))]
        public enum Named : long { Low = 1, Top = 9223372036854775807 }
        // Powers of two are numbers a double has exactly, however large.
        [Flags] public enum Bits : long { None = 0, Low = 1, Hi = 1L << 60 }
        public enum Power : long { Small = 1L << 53, Large = 1L << 60 }
        public record More(Bits Bits, Power Power, [property: System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonNumberEnumConverter<Named>))] Named AsNumber);

        public record Sizes(Tiny Tiny, Signed Signed, Small Small, Word Word, Plain Plain, Wide Wide, Big Big, Huge Huge, Exact Exact, Huge Fallback = Huge.Max);

        [ApiController, Route("api/sizes")]
        public class SizesController : ControllerBase
        {
            [HttpGet("max")] public Sizes Max() => new(Tiny.Max, Signed.Max, Small.Max, Word.Max, Plain.Max, Wide.Max, Big.Max, Huge.Max, Exact.Highest);
            [HttpGet("min")] public Sizes Min() => new(Tiny.None, Signed.Min, Small.Min, Word.None, Plain.Min, Wide.None, Big.Min, Huge.Middle, Exact.Lowest, Huge.None);
            [HttpPost] public Sizes Echo(Sizes sizes) => sizes;
            [HttpGet("huge/{huge}")] public string[] ByHuge(Huge huge) => [$"ByHuge {huge}"];
            [HttpGet("big")] public string[] ByBig([FromQuery] Big big) => [$"ByBig {big}"];
            [HttpGet("named/{named:long}")] public string[] ByNamed(Named named) => [$"ByNamed {named}"];
            [HttpPost("more")] public More More(More more) => more;
        }
        """;

    /// <summary>
    /// #235: every name a backend can give that is a C# keyword: types, members, enum members, parameters, type parameters, actions and hub methods.
    /// #243: the TypeScript family takes the same backend; the three types TypeScript cannot call so are renamed for it.
    /// </summary>
    public const string Keywords = """
        using System.Text.Json;
        using System.Text.Json.Serialization;
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.AspNetCore.SignalR;
        using Microsoft.Extensions.DependencyInjection;

        namespace Backend;

        public static class Startup
        {
            public static void Configure(IServiceCollection services) => services.AddControllers();
        }

        [JsonConverter(typeof(JsonStringEnumConverter))]
        [SignWeave.ClientRename("Choice", Targets = new[] { "typescript" })]
        public enum @enum { @default, @class, @event, await, var, record }

        public enum @long : long { @short = 1, @ulong = 9007199254740993 }

        public record @struct(string @namespace, int @int, @enum @enum, string await, @long @long = @long.@short, @enum @readonly = @enum.@event);

        [SignWeave.ClientRename("Klass", Targets = new[] { "typescript" })]
        public class @class
        {
            public string? @public { get; set; }
            public int @new { get; set; }
            public @enum @default { get; set; } = @enum.@class;
        }

        public record @params<@in>(@in @out, List<@in> @ref);

        public class @base
        {
            public string? @this { get; set; }
            [JsonExtensionData] public Dictionary<string, JsonElement>? @object { get; set; }
        }

        [JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
        [JsonDerivedType(typeof(@fixed), "fixed")]
        [JsonDerivedType(typeof(@checked), "checked")]
        public abstract record @abstract(string @virtual);
        public record @fixed(string @virtual, int @lock) : @abstract(@virtual);
        public record @checked(string @virtual, bool @is) : @abstract(@virtual);

        [SignWeave.ClientRename("Branch", Targets = new[] { "typescript" })]
        public class @switch
        {
            public int @case { get; set; }
            public string? @break { get; set; }
            public @sizeof? @sizeof { get; set; }
        }

        public class @sizeof
        {
            public int @typeof { get; set; }
        }

        // Contextual keywords that are no type names since C# 9 and 11, unless they are escaped.
        public record @file(string Name);
        public record @required(int Count);
        public record @scoped(@file @file, @required @required, @record @record);
        public record @record(int Id);

        public class @goto
        {
            public string @continue { get; set; } = "";
            public int @do { get; set; }
            public IFormFile? @extern { get; set; }
        }

        [ApiController, Route("api/kw")]
        public class @eventController : ControllerBase
        {
            [HttpPost("echo")] public @struct @return(@struct @struct) => @struct;

            [HttpGet("{class}/{await}")]
            public string[] @while(int @class, string await, [FromQuery] @enum @default = @enum.@default, [FromQuery] string? @null = null, [FromQuery] int[]? @foreach = null)
                => [$"while {@class} {await} {@default} {@null ?? "-"} {string.Join("+", @foreach ?? [])}"];

            [HttpGet("q")] public string[] @for([FromQuery] @switch @switch) => [$"for {@switch.@case} {@switch.@break} {@switch.@sizeof?.@typeof}"];
            [HttpPost("form")] public string[] @if([FromForm] @goto @goto) => [$"if {@goto.@continue} {@goto.@do}"];
            [HttpPost("plain")] public string[] @is([FromForm] string @const, [FromForm] int @uint) => [$"is {@const} {@uint}"];
            [HttpPost("generic")] public @params<@class> @using(@params<@class> @params) => @params;
            [HttpPost("poly")] public @abstract @try(@abstract @catch) => @catch;
            [HttpPost("base")] public @base @finally(@base @base) => @base;

            [HttpGet("multi")]
            [ProducesResponseType(typeof(@struct), 200), ProducesResponseType(typeof(@class), 404)]
            public IActionResult @else() => NotFound(new @class { @public = "p" });

            [HttpPost("types")] public @scoped ContextualTypes(@scoped value) => value;

            // Contextual keywords: identifiers everywhere but in certain places.
            [HttpGet("ctx")]
            public string[] Contextual(
                string var, string dynamic, string value, string from, string where, string select, string async, string nameof,
                string when, string and, string or, string not, string global, string file, string record, string yield,
                string partial, string get, string set, string init, string required, string scoped, string field, string with,
                string on, string by, string unmanaged, string notnull, string managed, string args, string nint)
                => [string.Join("", var, dynamic, value, from, where, select, async, nameof, when, and, or, not, global, file, record, yield,
                    partial, get, set, init, required, scoped, field, with, on, by, unmanaged, notnull, managed, args, nint)];
        }

        public interface IReceiver
        {
            Task @event(@struct @struct, int @class);
            Task @delegate();
        }

        public class @operatorHub : Hub<IReceiver>
        {
            public Task<@struct> @event(@struct @struct, string @params, string await) => Task.FromResult(@struct);
            public Task @void(int @int) => Task.CompletedTask;
        }
        """;

    /// <summary>#230: a controller without <c>[ApiController]</c>, whose parameters name no source.</summary>
    public const string PlainBinding = """
        using Microsoft.AspNetCore.Builder;
        using Microsoft.AspNetCore.Hosting;
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.Extensions.DependencyInjection;

        namespace Backend;

        public static class Startup
        {
            public static void Configure(IServiceCollection services)
            {
                services.AddControllers();
                services.AddSingleton<IStartupFilter, ConventionalRoutes>();
            }
        }

        // The conventional route of an MVC application, for the controller that has no route attribute.
        public sealed class ConventionalRoutes : IStartupFilter
        {
            public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
            {
                app.UseRouting();
                app.UseEndpoints(endpoints => endpoints.MapControllerRoute("default", "{controller=Home}/{action=Index}/{id?}"));
                next(app);
            };
        }

        public class Sort
        {
            public string? Field { get; set; }
            public bool Desc { get; set; }
        }

        public class Filter
        {
            public int Page { get; set; }
            public string? Text { get; set; }
            public Sort? Sort { get; set; }
            public List<string>? Tags { get; set; }
        }

        public record Item(int Id, string? Name = null);

        public enum Kind { One, Two }

        // Every kind of member a query object sends.
        public class Full
        {
            public int Page { get; set; }
            public string? Text { get; set; }
            public Sort? Sort { get; set; }
            public List<int>? Numbers { get; set; }
            public Kind Kind { get; set; }
            public Kind? Other { get; set; }
            public DateTime When { get; set; }
            public DateOnly? Day { get; set; }
            public Guid? Id { get; set; }
            public byte[]? Data { get; set; }
            [ModelBinder(Name = "q")] public string? Search { get; set; }
        }

        public class LoginModel
        {
            public string Email { get; set; } = "";
            public string Password { get; set; } = "";
        }

        // Members named like the route values every action has.
        public class AuditEntry
        {
            public string? Action { get; set; }
            public string? Controller { get; set; }
            public string? Note { get; set; }
        }

        // What makes the framework infer a body is the interface, not the attribute's base class.
        [AttributeUsage(AttributeTargets.Class)]
        public sealed class ApiBehaviourAttribute : Attribute, Microsoft.AspNetCore.Mvc.Infrastructure.IApiBehaviorMetadata
        {
        }

        [ApiBehaviour, Route("api/behaved")]
        public class BehavedController : ControllerBase
        {
            [HttpPost("create")] public string[] Create(Filter filter) => [$"Behaved {filter?.Page} {filter?.Text ?? "-"}"];
        }

        // No route attribute anywhere: reached through the conventional route only.
        public class HomeController : ControllerBase
        {
            public string[] Index() => ["Index"];
            [HttpPost] public string[] Edit(Item item) => [$"Edit {item?.Id}"];
            // A template, also an empty one, is an attribute route.
            [HttpGet("")] public string[] Root() => ["Root"];
        }

        // ApiExplorer describes a plain controller only when it is asked to.
        [Route("api/plain"), ApiExplorerSettings(IgnoreApi = false)]
        public class PlainController : ControllerBase
        {
            private static string Show(Filter? f) => f is null ? "null" : $"{f.Page} {f.Text ?? "-"} {f.Sort?.Field ?? "-"} {string.Join("+", f.Tags ?? [])}";
            private string Valid => ModelState.IsValid ? "" : " invalid";

            // An object, on every HTTP method.
            [HttpGet("search")] public string[] Search(Filter filter) => [$"Search {Show(filter)}{Valid}"];
            [HttpPost("create")] public string[] Create(Filter filter) => [$"Create {Show(filter)}{Valid}"];
            [HttpPut("put/{id}")] public string[] Put(int id, Filter filter) => [$"Put {id} {Show(filter)}{Valid}"];
            [HttpPatch("patch")] public string[] Patch(Filter filter) => [$"Patch {Show(filter)}{Valid}"];
            [HttpDelete("del")] public string[] Delete(Filter filter) => [$"Delete {Show(filter)}{Valid}"];
            [HttpPost("opt")] public string[] Opt(Filter? filter = null) => [$"Opt {Show(filter)}{Valid}"];
            [HttpPost("rec")] public string[] Rec(Item item) => [$"Rec {item?.Id} {item?.Name ?? "-"}{Valid}"];

            // The route has a value of a member's name, or of the parameter's.
            [HttpPost("item/{id}")] public string[] Member(Item item) => [$"Member {item?.Id} {item?.Name ?? "-"}{Valid}"];
            [HttpPost("named/{filter}")] public string[] Named(Filter filter) => [$"Named {Show(filter)}{Valid}"];

            // Two objects, and an object next to a value.
            [HttpPost("two")] public string[] Two(Filter first, Item second) => [$"Two {Show(first)} | {second?.Id} {second?.Name ?? "-"}{Valid}"];
            [HttpPost("mixed")] public string[] Mixed(Filter filter, int page) => [$"Mixed {Show(filter)} | {page}{Valid}"];

            // Collections of values, and what is no object with members.
            [HttpPost("list")] public string[] List(List<string> names) => [$"List {string.Join("+", names ?? [])}{Valid}"];
            [HttpGet("many")] public string[] Many(int[] ids) => [$"Many {string.Join("+", ids ?? [])}{Valid}"];
            [HttpPost("bytes")] public string[] Bytes(byte[] data) => [$"Bytes {data?.Length.ToString() ?? "null"}{Valid}"];
            [HttpPost("objs")] public string[] Objs(List<Item> items) => [$"Objs {string.Join("+", (items ?? []).Select(i => i.Id))}{Valid}"];
            [HttpPost("dict")] public string[] Dict(Dictionary<string, int> map) => [$"Dict {string.Join("+", (map ?? []).Select(e => e.Key + "=" + e.Value))}{Valid}"];
            [HttpPost("any")] public string[] Any(object anything) => [$"Any {anything?.GetType().Name ?? "null"}{Valid}"];

            // Every kind of member, in the query, in a form, and next to a file.
            private static string ShowFull(Full? f) => f is null ? "null"
                : $"{f.Page} {f.Text ?? "-"} {f.Sort?.Field ?? "-"}/{f.Sort?.Desc.ToString() ?? "-"} {string.Join("+", f.Numbers ?? [])} {f.Kind} {f.Other?.ToString() ?? "-"} "
                  + $"{f.When:O} {f.Day?.ToString("O") ?? "-"} {f.Id?.ToString() ?? "-"} {(f.Data is null ? "-" : Convert.ToHexString(f.Data))} {f.Search ?? "-"}";
            [HttpGet("full")] public string[] GetFull(Full full) => [$"GetFull {ShowFull(full)}{Valid}"];
            [HttpPost("full")] public string[] PostFull(Full full) => [$"PostFull {ShowFull(full)}{Valid}"];
            [HttpPut("upload")] public string[] Upload(IFormFile file, Full full) => [$"Upload {file?.FileName}:{file?.Length} {ShowFull(full)}{Valid}"];
            [HttpPost("login")] public string[] Login(LoginModel model) => [$"Login {model.Email} {model.Password}{Valid}"];

            // Members named like the route values "action" and "controller".
            [HttpGet("audit")] public string[] Audit(AuditEntry entry) => [$"Audit {entry.Action} {entry.Controller} {entry.Note}{Valid}"];
            [HttpPost("audit")] public string[] PostAudit(AuditEntry entry) => [$"PostAudit {entry.Action} {entry.Controller} {entry.Note}{Valid}"];

            // [Bind]: a prefix, and the members that are bound at all.
            [HttpGet("bound")] public string[] Bound([Bind(Prefix = "p")] Filter filter) => [$"Bound {Show(filter)}{Valid}"];
            [HttpGet("some")] public string[] Some([Bind("Page", "Text")] Filter filter) => [$"Some {Show(filter)}{Valid}"];
            [HttpPost("some")] public string[] PostSome([Bind("Page,Text")] Filter filter) => [$"PostSome {Show(filter)}{Valid}"];

            // What is converted from one text, and an explicit source.
            [HttpPost("kind")] public string[] PostKind(Kind kind) => [$"PostKind {kind}{Valid}"];
            [HttpPost("body")] public string[] Body([FromBody] Item item) => [$"Body {item?.Id}{Valid}"];
            [HttpPost("both/{id}")] public string[] Both(int id, [FromBody] Item item, Filter filter) => [$"Both {id} {item?.Id} | {Show(filter)}{Valid}"];
        }
        """;

    /// <summary>
    /// #73: the pitfalls no other backend takes to the framework: <c>[BindRequired]</c> on a query
    /// parameter and on a member of a query object, <c>[JsonExtensionData]</c> on a type of the
    /// backend's own, and a polymorphic payload of a hub method and of a hub event.
    /// </summary>
    public const string Pitfalls = """
        using System.Text.Json;
        using System.Text.Json.Serialization;
        using Microsoft.AspNetCore.Builder;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.AspNetCore.Mvc.ModelBinding;
        using Microsoft.AspNetCore.SignalR;
        using Microsoft.Extensions.DependencyInjection;

        namespace Backend;

        public static class Startup
        {
            public static void Configure(IServiceCollection services)
            {
                services.AddControllers();
                services.AddSignalR();
            }

            public static void Map(WebApplication app) => app.MapHub<DrawingHub>("/hubs/drawing");
        }

        public class Paging
        {
            [BindRequired] public int Page { get; set; }
            public int Size { get; set; } = 10;
        }

        public class Document
        {
            public string Title { get; set; } = "";
            [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
        }

        [JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
        [JsonDerivedType(typeof(Circle), "circle")]
        [JsonDerivedType(typeof(Square), "square")]
        public abstract record Shape(string Name);
        public sealed record Circle(string Name, double Radius) : Shape(Name);
        public sealed record Square(string Name, double Side) : Shape(Name);

        [ApiController, Route("api/pit")]
        public class PitController : ControllerBase
        {
            // [BindRequired]: the key has to be in the query, whatever the C# default says.
            [HttpGet("need")] public string[] Need([FromQuery, BindRequired] string term, [FromQuery, BindRequired] int page = 1) => [$"Need {term} {page}"];
            [HttpGet("paged")] public string[] Paged([FromQuery] Paging paging) => [$"Paged {paging.Page} {paging.Size}"];

            // Keys the type has no member for are collected, and written back.
            [HttpPost("doc")] public Document Doc(Document document) => document;
        }

        public interface IDrawingClient
        {
            Task Drawn(Shape shape);
        }

        public class DrawingHub : Hub<IDrawingClient>
        {
            public async Task<Shape> Draw(Shape shape)
            {
                await Clients.Caller.Drawn(shape);
                return shape;
            }
        }
        """;

    /// <summary>
    /// #232: actions that answer a <c>string</c>, in every form a controller has for it. MVC
    /// writes some of them as text and some as JSON, and for some the request's <c>Accept</c>
    /// decides.
    /// </summary>
    public const string TextResponses = """
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Http.HttpResults;
        using Microsoft.AspNetCore.Mvc;

        namespace Backend;

        public record Item(int Id);

        [ApiController, Route("api/text")]
        public class TextController : ControllerBase
        {
            // The value itself, which MVC hands to its output formatters.
            [HttpGet("plain")] public string Plain() => "plain";
            [HttpGet("awaited")] public Task<string> Awaited() => Task.FromResult("awaited");
            [HttpGet("wrapped")] public ActionResult<string> Wrapped() => "wrapped";
            [HttpGet("annotated"), ProducesResponseType<string>(200)] public IActionResult Annotated() => Ok("annotated");

            // Text that is JSON as well.
            [HttpGet("digits")] public string Digits() => "123";
            [HttpGet("quoted")] public string Quoted() => "\"q\"";
            [HttpGet("blank")] public string Blank() => "";

            // A typed result, which writes JSON itself.
            [HttpGet("typed")] public Ok<string> Typed() => TypedResults.Ok("typed");
            [HttpGet("typed-digits")] public Ok<string> TypedDigits() => TypedResults.Ok("123");
            [HttpGet("union/{id}")] public Results<Ok<string>, NotFound> Union(int id) => id > 0 ? TypedResults.Ok("union") : TypedResults.NotFound();

            // Content the action writes itself.
            [HttpGet("content"), ProducesResponseType<string>(200)] public IActionResult Written() => Content("content");
            [HttpGet("content-json"), ProducesResponseType<string>(200)] public IActionResult WrittenJson() => Content("\"content-json\"", "application/json");
            [HttpGet("latin"), ProducesResponseType<string>(200)] public IActionResult Latin() => Content("gr\u00FC\u00DFe", "text/plain", System.Text.Encoding.Latin1);
            [HttpGet("no-string"), ProducesResponseType<string>(200)] public IActionResult NoString() => Content("{\"a\":1}", "application/json");

            // No value.
            [HttpGet("nothing")] public string? Nothing() => null;
            [HttpGet("nothing-wrapped")] public ActionResult<string?> NothingWrapped() => (string?)null;
            [HttpGet("nothing-typed")] public Ok<string?> NothingTyped() => TypedResults.Ok<string?>(null);

            // [Produces] with a content type.
            [HttpGet("produces"), Produces("application/json")] public string Produces() => "produces";
            [HttpGet("produces-nothing"), Produces("application/json")] public string? ProducesNothing() => null;
            [HttpGet("produces-text"), Produces("text/plain")] public string ProducesText() => "produces-text";

            // Several arms.
            [HttpGet("found/{id}"), ProducesResponseType(404)] public ActionResult<string> Found(int id) => id > 0 ? "found" : NotFound();
            [HttpGet("refused"), ProducesResponseType<Item>(200), ProducesResponseType<string>(400)] public IActionResult Refused() => BadRequest("refused");

            // Not a string: JSON whatever the request accepts.
            [HttpGet("item")] public Item Item() => new(1);

            // What the request accepts, as the client sent it.
            [HttpGet("accept")] public string[] Accepted() => [Request.Headers.Accept.ToString()];
        }

        [ApiController, Route("api/json"), Produces("application/json")]
        public class JsonTextController : ControllerBase
        {
            [HttpGet("plain")] public string Plain() => "plain";
            [HttpGet("nothing")] public string? Nothing() => null;
        }

        [Route("plain/text")]
        public class PlainTextController : ControllerBase
        {
            [HttpGet("plain")] public string Plain() => "plain";
            [HttpGet("wrapped")] public ActionResult<string> Wrapped() => "wrapped";
            [HttpGet("typed")] public Ok<string> Typed() => TypedResults.Ok("typed");
            [HttpGet("nothing")] public string? Nothing() => null;
            [HttpGet("produces"), Produces("application/json")] public string Produces() => "produces";
        }
        """;

    /// <summary>
    /// #246: actions that answer <c>null</c>, in every form a controller has for a value that
    /// may be none, and the same forms for a value that is always there.
    /// </summary>
    public const string NullResponses = """
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Http.HttpResults;
        using Microsoft.AspNetCore.Mvc;

        namespace Backend;

        public record Item(int Id);

        [ApiController, Route("api/maybe")]
        public class MaybeController : ControllerBase
        {
            // id 0 is none.
            private static Item? Find(int id) => id > 0 ? new Item(id) : null;

            // A value MVC hands to its output formatters.
            [HttpGet("plain/{id}")] public Item? Plain(int id) => Find(id);
            [HttpGet("awaited/{id}")] public Task<Item?> Awaited(int id) => Task.FromResult(Find(id));
            [HttpGet("value-task/{id}")] public ValueTask<Item?> ValueTasked(int id) => new(Find(id));
            [HttpGet("wrapped/{id}")] public ActionResult<Item?> Wrapped(int id) => Find(id);
            [HttpGet("awaited-wrapped/{id}")] public async Task<ActionResult<Item?>> AwaitedWrapped(int id) { await Task.Yield(); return Find(id); }
            [HttpGet("annotated/{id}"), ProducesResponseType<Item>(200)] public IActionResult Annotated(int id) => Ok(Find(id));

            // A typed result, which writes its value itself.
            [HttpGet("typed/{id}")] public Ok<Item?> Typed(int id) => TypedResults.Ok(Find(id));
            [HttpGet("union/{id}")] public Results<Ok<Item?>, NotFound> Union(int id) => id >= 0 ? TypedResults.Ok(Find(id)) : TypedResults.NotFound();

            // Other bodies: a number, a string, a list.
            [HttpGet("number/{id}")] public int? Number(int id) => id > 0 ? id : null;
            [HttpGet("typed-number/{id}")] public Ok<int?> TypedNumber(int id) => TypedResults.Ok<int?>(id > 0 ? id : null);
            [HttpGet("text/{id}")] public string? Text(int id) => id > 0 ? "text" : id == 0 ? null : "";
            [HttpGet("typed-text/{id}")] public Ok<string?> TypedText(int id) => TypedResults.Ok(id > 0 ? "text" : id == 0 ? null : "");
            [HttpGet("list/{id}")] public List<Item>? List(int id) => id > 0 ? [new Item(id)] : null;

            // Declared as always there, and null all the same.
            [HttpGet("never/{id}")] public Item Never(int id) => Find(id)!;
            [HttpGet("never-text/{id}")] public string NeverText(int id) => id > 0 ? "text" : id == 0 ? null! : "";
            [HttpGet("never-union/{id}")] public Results<Ok<Item>, NotFound> NeverUnion(int id) => TypedResults.Ok(Find(id)!);
        }

        #nullable disable
        // Code without nullable annotations: nothing says whether a reference may be null.
        [ApiController, Route("api/oblivious")]
        public class ObliviousController : ControllerBase
        {
            [HttpGet("item/{id}")] public Item Item(int id) => id > 0 ? new Item(id) : null;
            [HttpGet("text/{id}")] public ActionResult<string> Text(int id) => id > 0 ? "text" : null;
            [HttpGet("number/{id}")] public int Number(int id) => id;
        }
        #nullable restore
        """;

    /// <summary>
    /// #233: a backend whose options have a <c>JsonStringEnumConverter&lt;T&gt;</c>. Its converters
    /// refuse a number, and their policies differ by more than case, so the backend reads only
    /// the names it writes itself.
    /// </summary>
    /// <param name="converters">The statements that add the converters to <c>o.JsonSerializerOptions</c>.</param>
    /// <param name="propertyConverter">
    /// Whether a property of the enum with a converter in the options has a converter of its
    /// own, which wins there and writes the names as written.
    /// </param>
    public static string EnumConverters(string converters, bool propertyConverter = true) => $$"""
        using System.Text.Json;
        using System.Text.Json.Serialization;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.Extensions.DependencyInjection;

        namespace Backend;

        public enum Priority { VeryLow, VeryHigh }
        public enum Colour { DarkRed, PaleGreen }

        public record Job(Priority Priority, Colour Colour, {{(propertyConverter ? "[property: JsonConverter(typeof(JsonStringEnumConverter))] " : "")}}Priority AsWritten);

        public static class Startup
        {
            public static void Configure(IServiceCollection services)
                => services.AddControllers().AddJsonOptions(o =>
                {
                    {{converters}}
                });
        }

        [ApiController, Route("api/jobs")]
        public class JobsController : ControllerBase
        {
            [HttpGet] public Job Get() => new(Priority.VeryLow, Colour.PaleGreen, Priority.VeryHigh);
            [HttpPost] public Job Echo(Job job) => job;
        }
        """;

    /// <summary>#233: a <c>[Flags]</c> enum whose converter in the options refuses a number, so a combination has to be sent as names.</summary>
    public const string FlagsEnumConverter = """
        using System.Text.Json;
        using System.Text.Json.Serialization;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.Extensions.DependencyInjection;

        namespace Backend;

        [Flags] public enum Access { None = 0, Read = 1, Write = 2 }

        public record Grant(Access Access);

        public static class Startup
        {
            public static void Configure(IServiceCollection services)
                => services.AddControllers().AddJsonOptions(o =>
                    o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter<Access>(null, allowIntegerValues: false)));
        }

        [ApiController, Route("api/grants")]
        public class GrantsController : ControllerBase
        {
            [HttpPost] public Grant Echo(Grant grant) => grant;
        }
        """;

    /// <summary>The converter for one enum alone: every other enum is a number.</summary>
    public const string OneEnumConverter =
        "o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter<Priority>(JsonNamingPolicy.SnakeCaseLower, allowIntegerValues: false));";

    /// <summary>The converter for one enum in front of the converter for every enum.</summary>
    public const string OneEnumConverterBeforeTheGeneralOne =
        OneEnumConverter + " o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false));";
    /// <summary>#240: parameters an action reads from a header.</summary>
    public const string Headers = """
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.AspNetCore.Mvc.ModelBinding;

        namespace Backend;

        public enum Level { Low, High }

        public record Draft(string Title);

        public readonly record struct Code(string Text)
        {
            public static bool TryParse(string? text, out Code code)
            {
                code = new Code(text ?? "");
                return text is { Length: 3 };
            }
        }

        public class Trace
        {
            public string? Id { get; set; }
            public int Depth { get; set; }
        }

        public class Marked
        {
            [FromHeader(Name = "X-Trace")] public string? Id { get; set; }
            [FromHeader] public int Depth { get; set; }
        }

        public class Listing
        {
            [FromHeader(Name = "X-Tenant")] public string? Tenant { get; set; }
            public int Page { get; set; }
        }

        public class Upload
        {
            [FromHeader(Name = "X-Tenant")] public string? Tenant { get; set; }
            public string? Title { get; set; }
        }

        [ApiController, Route("api/h")]
        public class HeadController : ControllerBase
        {
            private static string Show(object? value) => value switch
            {
                null => "null",
                DateTime date => date.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture),
                DateTimeOffset date => date.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
                DateOnly day => day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                IFormattable formattable => formattable.ToString(null, System.Globalization.CultureInfo.InvariantCulture),
                _ => value.ToString()!,
            };

            [HttpGet("named")] public string[] Named([FromHeader(Name = "X-Tenant")] string tenant) => [$"Named {tenant}"];
            [HttpGet("own")] public string[] Own([FromHeader] string tenantId) => [$"Own {tenantId}"];
            [HttpGet("number")] public string[] Number([FromHeader] int n) => [$"Number {Show(n)}"];
            [HttpGet("price")] public string[] Price([FromHeader] decimal price) => [$"Price {Show(price)}"];
            [HttpGet("flag")] public string[] Flag([FromHeader] bool flag) => [$"Flag {flag}"];
            [HttpGet("guid")] public string[] Id([FromHeader] Guid id) => [$"Id {id}"];
            [HttpGet("date")] public string[] Date([FromHeader] DateTime at) => [$"Date {Show(at)}"];
            [HttpGet("offset")] public string[] Offset([FromHeader] DateTimeOffset at) => [$"Offset {Show(at)}"];
            [HttpGet("day")] public string[] Day([FromHeader] DateOnly day) => [$"Day {Show(day)}"];
            [HttpGet("level")] public string[] Lvl([FromHeader] Level level) => [$"Lvl {level}"];
            [HttpGet("bytes")] public string[] Bytes([FromHeader] byte[] data) => [$"Bytes {string.Join("-", data)}"];
            [HttpGet("code")] public string[] Coded([FromHeader] Code code) => [$"Coded {code.Text}"];
            [HttpGet("optional")] public string[] Optional([FromHeader] string? tenant, [FromHeader] int? n) => [$"Optional {Show(tenant)} {Show(n)}"];
            [HttpGet("defaulted")] public string[] Defaulted([FromHeader] string tenant = "none", [FromHeader] int n = 5) => [$"Defaulted {tenant} {n}"];
            [HttpGet("texts")] public string[] Texts([FromHeader] string[] tags) => [$"Texts {string.Join("|", tags)}"];
            [HttpGet("numbers")] public string[] Numbers([FromHeader] IEnumerable<int> ids) => [$"Numbers {string.Join("|", ids)}"];
            [HttpGet("levels")] public string[] Levels([FromHeader] List<Level> levels) => [$"Levels {string.Join("|", levels)}"];
            [HttpGet("object")] public string[] Object([FromHeader] Trace trace) => [$"Object {Show(trace.Id)} {trace.Depth}"];
            [HttpGet("marked")] public string[] Members([FromHeader] Marked marked) => [$"Members {Show(marked.Id)} {marked.Depth}"];
            [HttpGet("listing")] public string[] List([FromQuery] Listing listing) => [$"List {Show(listing.Tenant)} {listing.Page}"];
            [HttpPost("upload")] public string[] Send([FromForm] Upload upload) => [$"Send {Show(upload.Tenant)} {Show(upload.Title)}"];
            [HttpPost("place")] public string[] Place([FromHeader(Name = "Idempotency-Key")] string key, Draft draft, int copies = 1) => [$"Place {key} {draft.Title} {copies}"];
            [HttpPut("mixed/{id}")] public string[] Mixed(int id, [FromHeader(Name = "If-Match")] string? etag, Draft draft, [FromHeader] Level level = Level.Low, string? note = null) => [$"Mixed {id} {Show(etag)} {draft.Title} {level} {Show(note)}"];
            [HttpGet("needed")] public string[] Needed([FromHeader, BindRequired] int n = 1) => [$"Needed {n}"];
            [HttpGet("etags")] public string[] Etags([FromHeader(Name = "If-None-Match")] string[] etags) => [$"Etags {string.Join("|", etags)}"];
            [HttpPost("typed")] public string[] Typed([FromHeader(Name = "Content-Type")] string? contentType, Draft draft, [FromHeader(Name = "Transfer-Encoding")] string? framing = null)
                => [$"Typed {contentType} {draft.Title}"];
            [HttpGet("length")] public string[] Length([FromHeader(Name = "Content-Length")] long? length, [FromHeader(Name = "X Bad")] string? bad) => [$"Length {Show(length)} {Show(bad)}"];
        }

        [Route("plain/h")]
        public class PlainHeadController : ControllerBase
        {
            [HttpGet("named")] public string[] Named([FromHeader(Name = "X-Tenant")] string tenant) => [$"Named {tenant ?? "null"} {ModelState.IsValid}"];
        }
        """;

    /// <summary>#242: what makes a missing value invalid whatever the C# default of its parameter or member.</summary>
    public const string Required = """
        using System.ComponentModel.DataAnnotations;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.AspNetCore.Mvc.ModelBinding;

        namespace Backend;

        public class Filter
        {
            [BindRequired] public string? Tag { get; set; }
            [Required] public int Size { get; set; } = 10;
            [Required] public int? Limit { get; set; }
            [Required] public int? Depth { get; set; } = 2;
            [Required] public string Text { get; set; } = "x";
            [Required] public string? Note { get; set; }
            public string Plain { get; set; } = "p";
            [BindRequired] public int Page { get; set; } = 1;
        }

        public record Rec([BindRequired] int A = 1, [property: BindRequired] int B = 2, int C = 3, [Required] int? D = 4);

        [BindRequired]
        public class Whole
        {
            public int A { get; set; } = 1;
            [BindNever] public int B { get; set; } = 2;
        }

        [BindRequired] public record RecCls(int A = 1, int B = 2) { public int Extra { get; set; } = 3; }
        public record RecNever([BindNever] int A = 1, int B = 2);
        [BindRequired] public class BaseB { public int A { get; set; } = 1; }
        public class DerivedB : BaseB { public int B { get; set; } = 2; }
        public class BaseQ { public int A { get; set; } = 1; }
        [BindRequired] public class DerivedQ : BaseQ { public int B { get; set; } = 2; }
        [BindNever] public class Never
        {
            public int A { get; set; } = 1;
            [BindRequired] public int B { get; set; } = 2;
        }
        public class Outer { public Whole? Inner { get; set; } public int N { get; set; } = 1; }
        public class Body
        {
            [BindRequired] public int A { get; set; } = 1;
            [Required] public int? B { get; set; }
        }

        public class Sheet
        {
            [BindRequired] public int Count { get; set; } = 1;
            [Required] public string? Title { get; set; }
            public int Copies { get; set; } = 1;
        }

        [ApiController, Route("api/r")]
        public class NeedController : ControllerBase
        {
            [HttpGet("bind")] public string[] Bind([BindRequired] int page = 1) => [$"Bind {page}"];
            [HttpGet("bind-text")] public string[] BindText([BindRequired] string? q = null) => [$"BindText {q}"];
            [HttpGet("req-int")] public string[] ReqInt([Required] int page = 1) => [$"ReqInt {page}"];
            [HttpGet("req-nullable")] public string[] ReqNullable([Required] int? page = 1) => [$"ReqNullable {page}"];
            [HttpGet("req-text")] public string[] ReqText([Required] string q = "x") => [$"ReqText {q}"];
            [HttpGet("req-text-nullable")] public string[] ReqTextNullable([Required] string? q = null) => [$"ReqTextNullable {q}"];
            [HttpGet("text")] public string[] Text(string q = "x") => [$"Text {q}"];
            [HttpGet("int")] public string[] Int(int page = 1) => [$"Int {page}"];
            [HttpGet("range")] public string[] Ranged([Range(1, 5)] int page = 1) => [$"Ranged {page}"];
            [HttpGet("filter")] public string[] Filtered([FromQuery] Filter filter)
                => [$"Filtered {filter.Page} {filter.Tag} {filter.Size} {filter.Limit} {filter.Depth} {filter.Text} {filter.Note} {filter.Plain}"];
            [HttpGet("rec")] public string[] Recorded([FromQuery] Rec rec) => [$"Recorded {rec.A} {rec.B} {rec.C} {rec.D}"];
            [HttpGet("whole")] public string[] Wholly([FromQuery] Whole whole) => [$"Wholly {whole.A} {whole.B}"];
            [HttpGet("rec-cls")] public string[] RecClass([FromQuery] RecCls rec) => [$"RecClass {rec.A} {rec.B} {rec.Extra}"];
            [HttpGet("rec-never")] public string[] RecNever([FromQuery] RecNever rec) => [$"RecNever {rec.A} {rec.B}"];
            [HttpGet("derived-b")] public string[] DerivedOfRequired([FromQuery] DerivedB d) => [$"DerivedOfRequired {d.A} {d.B}"];
            [HttpGet("base-q")] public string[] BaseOfDerived([FromQuery] BaseQ b) => [$"BaseOfDerived {b.A}"];
            [HttpGet("derived-q")] public string[] DerivedRequired([FromQuery] DerivedQ d) => [$"DerivedRequired {d.A} {d.B}"];
            [HttpGet("never")] public string[] NeverBound([FromQuery] Never never) => [$"NeverBound {never.A} {never.B}"];
            [HttpGet("outer")] public string[] Nested([FromQuery] Outer outer) => [$"Nested {outer.Inner?.A} {outer.N}"];
            [HttpPost("body")] public string[] Posted(Body body) => [$"Posted {body.A} {body.B}"];
            [HttpPost("form")] public string[] Form([FromForm] Sheet sheet) => [$"Form {sheet.Count} {sheet.Title} {sheet.Copies}"];
            [HttpGet("header")] public string[] Header([FromHeader, Required] int? n = 1) => [$"Header {n}"];
            [HttpGet("route/{page?}")] public string[] Route([BindRequired] int page = 1) => [$"Route {page}"];
        }

        [Route("plain/r")]
        public class PlainNeedController : ControllerBase
        {
            [HttpGet("bind")] public string[] Bind([BindRequired] int page = 1) => [$"Bind {page} {ModelState.IsValid}"];
            [HttpGet("req-nullable")] public string[] ReqNullable([Required] int? page = 1) => [$"ReqNullable {page} {ModelState.IsValid}"];
            [HttpGet("filter")] public string[] Filtered(Filter filter) => [$"Filtered {filter.Page} {ModelState.IsValid}"];
        }
        """;

    /// <summary>#229: services of a concrete type that an action takes without <c>[FromServices]</c>.</summary>
    public const string Services = """
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.Extensions.DependencyInjection;
        using Microsoft.Extensions.DependencyInjection.Extensions;
        using Microsoft.Extensions.Hosting;

        namespace Backend;

        public sealed class Clock { public string Now => "noon"; }
        public sealed class Dead { public string Name { get; set; } = "dead"; }
        public sealed class Settings { public string Name { get; set; } = "settings"; }
        public interface IStore { string Name { get; } }
        public sealed class Store : IStore { public string Name { get; set; } = "store"; }
        public sealed class Typed { public string Name => "typed"; }
        public sealed class Made(string name) { public string Name => name; }
        public sealed class Built { public string Name { get; set; } = "built"; }
        public sealed class Tried { public string Name => "tried"; }
        public sealed class Described { public string Name => "described"; }
        public sealed class Api(System.Net.Http.HttpClient http) { public string Name => http is null ? "none" : "api"; }
        public sealed class Worker : BackgroundService
        {
            public string Name { get; set; } = "worker";
            protected override Task ExecuteAsync(CancellationToken stoppingToken) => Task.CompletedTask;
        }
        public sealed class Keyed { public string Name { get; set; } = "keyed"; }
        public class Repo<T> { public string Name => typeof(T).Name; }
        public sealed class Helper { public string Name => "helper"; }
        public sealed class Plain { public string Name { get; set; } = "plain"; }
        public record Item(int Id);

        public static class Registrations
        {
            // An extension method of the backend's own, as a project keeps its registrations.
            public static IServiceCollection AddBackend(this IServiceCollection services)
            {
                services.AddScoped<Helper>();
                return services;
            }

            // Nobody calls this one: what it registers is not in the container.
            public static IServiceCollection AddUnused(this IServiceCollection services) => services.AddScoped<Dead>();
        }

        public static class Startup
        {
            public static void Configure(IServiceCollection services)
            {
                services.AddSingleton<Clock>();
                services.AddScoped<IStore, Store>();
                services.AddTransient(typeof(Typed));
                services.AddSingleton(new Made("made"));
                services.AddScoped<Built>(_ => new Built());
                services.TryAddScoped<Tried>();
                services.Add(new ServiceDescriptor(typeof(Described), typeof(Described), ServiceLifetime.Scoped));
                services.AddHttpClient<Api>();
                services.AddHostedService<Worker>();
                services.AddKeyedSingleton<Keyed>("k");
                services.AddScoped(typeof(Repo<>));
                services.AddBackend();
                services.AddSingleton<Settings>();
                services.AddHttpContextAccessor();
            }
        }

        [ApiController, Route("api/s")]
        public class SvcController : ControllerBase
        {
            [HttpGet("clock")] public string[] Clock(Clock clock, int n) => [$"Clock {clock.Now} {n}"];
            [HttpPost("clock")] public string[] ClockAndBody(Clock clock, Item item) => [$"ClockAndBody {clock.Now} {item.Id}"];
            [HttpPost("store")] public string[] Store(Store store) => [$"Store {store.Name}"];
            [HttpPost("typed")] public string[] Typed(Typed typed) => [$"Typed {typed.Name}"];
            [HttpPost("made")] public string[] Made(Made made) => [$"Made {made.Name}"];
            [HttpPost("built")] public string[] Built(Built built) => [$"Built {built.Name}"];
            [HttpPost("tried")] public string[] Tried(Tried tried) => [$"Tried {tried.Name}"];
            [HttpPost("described")] public string[] Described(Described described) => [$"Described {described.Name}"];
            [HttpPost("api")] public string[] Api(Api api) => [$"Api {api.Name}"];
            [HttpPost("http")] public string[] Http(System.Net.Http.HttpClient http) => [$"Http {http is not null}"];
            [HttpPost("worker")] public string[] Worker(Worker worker) => [$"Worker {worker.Name}"];
            [HttpPost("keyed")] public string[] Keyed(Keyed keyed) => [$"Keyed {keyed.Name}"];
            [HttpPost("keyed-named")] public string[] KeyedNamed([FromKeyedServices("k")] Keyed keyed) => [$"KeyedNamed {keyed.Name}"];
            [HttpPost("repo")] public string[] Repo(Repo<Item> repo) => [$"Repo {repo.Name}"];
            [HttpPost("helper")] public string[] Helper(Helper helper) => [$"Helper {helper.Name}"];
            [HttpPost("plain")] public string[] Plain(Plain plain) => [$"Plain {plain.Name}"];
            [HttpPost("explicit")] public string[] Explicit([FromBody] Built built) => [$"Explicit {built.Name}"];
            [HttpPost("dead")] public string[] Dead(Dead dead) => [$"Dead {dead.Name}"];
            [HttpPost("settings")] public string[] Settings(Settings settings) => [$"Settings {settings.Name}"];
            [HttpPost("accessor")] public string[] Accessor(IHttpContextAccessor accessor) => [$"Accessor {accessor.HttpContext is not null}"];
            [HttpPost("file")] public string[] File(IFormFile file) => [$"File {file.FileName}"];
            [HttpPost("files")] public string[] Files(IFormFileCollection files) => [$"Files {files.Count}"];
            [HttpPost("fields")] public string[] Fields(IFormCollection fields) => [$"Fields {fields.Count}"];
        }

        [Route("plain/s")]
        public class PlainSvcController : ControllerBase
        {
            [HttpGet("built")] public string[] Built(Built built, int n) => [$"Built {built.Name} {n}"];
            [HttpGet("clock")] public string[] Clock(Clock clock, int n) => [$"Clock {clock.Now} {n}"];
            [HttpGet("made")] public string[] Made(Made made, int n) => [$"Made {made?.Name} {n}"];
        }
        """;

    /// <summary>
    /// #267: actions whose success body nobody declares (<c>IActionResult</c>, a result class with
    /// a value), and arms declared without a body that the server answers with one all the same.
    /// </summary>
    public const string UnknownBodies = """
        using System.Text;
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Mvc;

        namespace Backend;

        public record Item(int Id, string Name);

        /// <summary>A body without a Content-Type.</summary>
        public sealed class RawResult : IActionResult
        {
            public Task ExecuteResultAsync(ActionContext context) => context.HttpContext.Response.Body.WriteAsync(new byte[] { 1, 2, 3 }).AsTask();
        }

        /// <summary>Server-sent events that never end.</summary>
        public sealed class EventsResult : IActionResult
        {
            public async Task ExecuteResultAsync(ActionContext context)
            {
                var response = context.HttpContext.Response;
                response.ContentType = "text/event-stream";
                try
                {
                    while (true)
                    {
                        await response.WriteAsync("data: tick\n\n", context.HttpContext.RequestAborted);
                        await response.Body.FlushAsync(context.HttpContext.RequestAborted);
                        await Task.Delay(50, context.HttpContext.RequestAborted);
                    }
                }
                catch (OperationCanceledException)
                {
                }
            }
        }

        /// <summary>A response whose headers are sent without a Content-Type, and then no byte.</summary>
        public sealed class StartedEmptyResult : IActionResult
        {
            public Task ExecuteResultAsync(ActionContext context) => context.HttpContext.Response.StartAsync();
        }

        /// <summary>
        /// A file whose first part arrives at once and whose rest only after a long while, or a
        /// text that never ends, with the given status and content type.
        /// </summary>
        public sealed class SlowResult(int status, string contentType, bool endless) : IActionResult
        {
            public async Task ExecuteResultAsync(ActionContext context)
            {
                var response = context.HttpContext.Response;
                response.StatusCode = status;
                response.ContentType = contentType;
                try
                {
                    await response.Body.WriteAsync(new byte[64 * 1024], context.HttpContext.RequestAborted);
                    await response.Body.FlushAsync(context.HttpContext.RequestAborted);
                    do
                    {
                        await Task.Delay(endless ? 50 : 30_000, context.HttpContext.RequestAborted);
                        await response.Body.WriteAsync(new byte[] { 0x41 }, context.HttpContext.RequestAborted);
                        await response.Body.FlushAsync(context.HttpContext.RequestAborted);
                    }
                    while (endless);
                }
                catch (OperationCanceledException)
                {
                }
            }
        }

        [ApiController, Route("api/unknown")]
        public class UnknownController : ControllerBase
        {
            // A status only the action knows, and never a body (#267): no untyped body.
            [HttpGet("status")] public StatusCodeResult Status() => StatusCode(202);
            [HttpGet("started-empty")] public IActionResult StartedEmpty() => new StartedEmptyResult();
            [HttpGet("csv")] public IActionResult Csv() => Content("a,b\n1,2\n", "text/csv");
            [HttpGet("html")] public IActionResult Html() => Content("<p>x</p>", "text/html");
            [HttpGet("slow")] public IActionResult Slow() => new SlowResult(200, "application/octet-stream", endless: false);

            // A body that never ends, on a declared error status and on one nobody declares,
            // of an untyped and of a typed operation.
            [HttpGet("endless"), ProducesResponseType<Item>(404)]
            public IActionResult Endless(int code) => new SlowResult(code, "application/json", endless: true);
            [HttpGet("endless-typed")]
            public async Task<Microsoft.AspNetCore.Http.HttpResults.Results<Microsoft.AspNetCore.Http.HttpResults.Ok<Item>, Microsoft.AspNetCore.Http.HttpResults.NotFound<Item>>> EndlessTyped(int code)
            {
                await new SlowResult(code, "application/json", endless: true).ExecuteResultAsync(ControllerContext);
                return TypedResults.NotFound(new Item(0, "never"));
            }

            private static readonly byte[] Pdf = [0x25, 0x50, 0x44, 0x46, 0x2D, 0x00, 0xFF, 0x0A];

            [HttpGet("json")] public IActionResult Json() => Ok(new Item(1, "one"));
            [HttpGet("text")] public IActionResult Text() => Ok("plain");
            [HttpGet("empty-text")] public IActionResult EmptyText() => Content("", "text/plain");
            [HttpGet("latin")] public IActionResult Latin() => Content("Grüße", "text/plain", Encoding.Latin1);
            [HttpGet("pdf")] public IActionResult File() => File(Pdf, "application/pdf", "report.pdf");
            [HttpGet("octets")] public async Task<IActionResult> Octets() { await Task.Yield(); return File(new byte[] { 1, 2, 3 }, "application/octet-stream"); }
            [HttpGet("none")] public IActionResult None() => NoContent();
            [HttpGet("empty")] public IActionResult Empty() => Ok();
            [HttpGet("null")] public IActionResult Null() => Content("null", "application/json");
            [HttpGet("broken")] public IActionResult Broken() => Content("{oops", "application/json");
            [HttpGet("raw")] public IActionResult Raw() => new RawResult();
            [HttpGet("events")] public IActionResult Events() => new EventsResult();
            [HttpHead("head")] public IActionResult Head() => File(Pdf, "application/pdf", "report.pdf");
            [HttpGet("result")] public IResult Result() => Results.Ok(new Item(2, "two"));

            // A result class with a value on a success status, and on an error status.
            [HttpPost("created")] public CreatedResult Created() => Created("/api/unknown/json", new Item(3, "three"));
            [HttpGet("accepted")] public AcceptedResult Accepted() => Accepted(new Item(4, "four"));
            [HttpGet("refused")] public BadRequestObjectResult Refused() => BadRequest("no");
            [HttpGet("taken")] public ConflictObjectResult Taken() => new(new System.IO.MemoryStream(Pdf)) { ContentTypes = { "application/pdf" } };

            // The status declared, the body not: the server answers with one all the same.
            [HttpPost("made"), ProducesResponseType(201), ProducesResponseType(typeof(void), 404)]
            public IActionResult Made(int id) => id == 0 ? NotFound() : Created("/api/unknown/json", new Item(id, "made"));
            [HttpPost("touched"), ProducesResponseType(200)] public IActionResult Touched() => Ok(new Item(5, "touched"));
        }
        """;

    /// <summary>
    /// #321: success annotations without a type on results that do not say what they write. The
    /// annotation names the status; the body stays what the action writes, untyped.
    /// </summary>
    public const string UntypedAnnotations = """
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Mvc;

        namespace Backend;

        public record Item(int Id, string Name);

        [ApiController, Route("api/annotated")]
        public class AnnotatedController : ControllerBase
        {
            // One success status declared without a type.
            [HttpGet("item"), ProducesResponseType(200)] public IActionResult Item() => Ok(new Item(1, "one"));
            [HttpGet("text"), ProducesResponseType(200)] public IActionResult Text() => Ok("plain");
            [HttpGet("empty"), ProducesResponseType(200)] public IActionResult Empty() => Ok();
            [HttpGet("none"), ProducesResponseType(204)] public IActionResult None() => NoContent();
            [HttpPost("accepted"), ProducesResponseType(202)] public IActionResult Accept() => Accepted(new Item(2, "two"));
            [HttpPost("created"), ProducesResponseType(201)] public async Task<IActionResult> Create() { await Task.Yield(); return Created("/api/annotated/item", new Item(3, "three")); }
            [HttpGet("result"), ProducesResponseType(200)] public IResult Result() => Results.Ok(new Item(4, "four"));
            [HttpGet("class"), ProducesResponseType(200)] public OkObjectResult Class() => Ok(new Item(5, "five"));

            // Several statuses declared without a type, and an error status beside them.
            [HttpPost("either"), ProducesResponseType(200), ProducesResponseType(202)]
            public IActionResult Either(int mode) => mode switch
            {
                0 => Ok(new Item(6, "six")),
                1 => Accepted(new Item(7, "seven")),
                2 => Accepted(),
                _ => Ok(),
            };
            [HttpGet("maybe"), ProducesResponseType(200), ProducesResponseType(204)]
            public IActionResult Maybe(int id) => id == 0 ? NoContent() : Ok(new Item(id, "maybe"));
            [HttpGet("find"), ProducesResponseType(200), ProducesResponseType(404)]
            public IActionResult Find(int id) => id == 0 ? NotFound() : Ok(new Item(id, "found"));

            // What does not change: typeof(void) says there is no body, a status code alone writes none.
            [HttpGet("void"), ProducesResponseType(typeof(void), 200)] public IActionResult Void() => Ok(new Item(8, "eight"));
            [HttpGet("status"), ProducesResponseType(200)] public StatusCodeResult Status() => StatusCode(200);
            // A status the annotation does not declare.
            [HttpGet("gone"), ProducesResponseType(200)] public IActionResult Gone() => NoContent();
        }

        /// <summary>How many endless bodies the server stopped writing because the client let go of them.</summary>
        public static class Aborts
        {
            private static int _count;
            public static int Count => Volatile.Read(ref _count);
            public static void Add() => Interlocked.Increment(ref _count);
        }

        /// <summary>A body that never ends, with the given content type.</summary>
        public sealed class EndlessResult(string contentType) : IActionResult
        {
            public async Task ExecuteResultAsync(ActionContext context)
            {
                var response = context.HttpContext.Response;
                response.ContentType = contentType;
                try
                {
                    while (true)
                    {
                        await response.Body.WriteAsync(System.Text.Encoding.ASCII.GetBytes(contentType == "text/event-stream" ? "data: tick\n\n" : "xxxx"), context.HttpContext.RequestAborted);
                        await response.Body.FlushAsync(context.HttpContext.RequestAborted);
                        await Task.Delay(50, context.HttpContext.RequestAborted);
                    }
                }
                catch (Exception e) when (e is OperationCanceledException or System.IO.IOException)
                {
                    Aborts.Add();
                }
            }
        }

        /// <summary>The same bodies under an annotation without a type, and without one ("plain").</summary>
        [ApiController, Route("api/bodies")]
        public class BodiesController : ControllerBase
        {
            private static readonly byte[] Pdf = [0x25, 0x50, 0x44, 0x46, 0x2D, 0x00, 0xFF, 0x0A];

            [HttpGet("file"), ProducesResponseType(200)] public IActionResult File() => File(Pdf, "application/pdf", "a.pdf");
            [HttpGet("plain-file")] public IActionResult PlainFile() => File(Pdf, "application/pdf", "a.pdf");
            [HttpGet("endless"), ProducesResponseType(200)] public IActionResult Endless() => new EndlessResult("application/octet-stream");
            [HttpGet("plain-endless")] public IActionResult PlainEndless() => new EndlessResult("application/octet-stream");
            [HttpGet("events"), ProducesResponseType(200)] public IActionResult Events() => new EndlessResult("text/event-stream");
            [HttpHead("head"), ProducesResponseType(200)] public IActionResult Head() => File(Pdf, "application/pdf", "a.pdf");
            [HttpGet("problem"), ProducesResponseType(200)]
            public IActionResult Problem200() => new ObjectResult(new ProblemDetails { Status = 200, Title = "fine" }) { StatusCode = 200, ContentTypes = { "application/problem+json" } };
            [HttpGet("empty-json"), ProducesResponseType(200)] public IActionResult EmptyJson() => Content("", "application/json");
            [HttpGet("broken"), ProducesResponseType(200)] public IActionResult Broken() => Content("{oops", "application/json");
            [HttpGet("plain-broken")] public IActionResult PlainBroken() => Content("{oops", "application/json");
            [HttpGet("aborted")] public int Aborted() => Aborts.Count;

            // An untyped 200 beside a 204 (#321): EnsureSuccess() returns object?, null for the 204.
            [HttpGet("some"), ProducesResponseType(200), ProducesResponseType(204)]
            public IActionResult Some(int mode) => mode switch
            {
                0 => Ok(new Item(1, "one")),
                1 => Ok(),
                2 => NoContent(),
                3 => NotFound(),
                _ => File(Pdf, "application/pdf", "a.pdf"),
            };
        }
        """;

    /// <summary>
    /// #267: an error status whose value nobody declares, next to a global body for the same
    /// status. The arm has both bodies, which a client cannot tell apart.
    /// </summary>
    public const string UnknownBesideGlobal = """
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.Extensions.DependencyInjection;

        namespace Backend;

        public sealed record ErrorInfo(string Code);

        public static class Startup
        {
            public static void Configure(IServiceCollection services)
                => services.Configure<MvcOptions>(options => options.Filters.Add(new ProducesResponseTypeAttribute<ErrorInfo>(400)));
        }

        [ApiController, Route("api/refusals")]
        public class RefusalsController : ControllerBase
        {
            [HttpGet("file")] public BadRequestObjectResult File() => new(new System.IO.MemoryStream([0x25, 0x50, 0x44, 0x46, 0x00, 0xFF])) { ContentTypes = { "application/pdf" } };
            [HttpGet("text")] public BadRequestObjectResult Text() => BadRequest("no");
            [HttpGet("error")] public BadRequestObjectResult Error() => BadRequest(new ErrorInfo("taken"));
        }
        """;

    /// <summary>
    /// #268: actions that stream their response as server-sent events and never end: those
    /// whose signature or attributes show it, which the clients leave out, and those that only
    /// their code makes a stream, which the clients have and must not read; and an async
    /// enumerable, which MVC writes as one JSON array.
    /// </summary>
    public const string Streams = """
        using System.Runtime.CompilerServices;
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Http.HttpResults;
        using Microsoft.AspNetCore.Mvc;

        namespace Backend;

        /// <summary>A type that only a stream's annotation names.</summary>
        public record Tick(string Data);

        /// <summary>A type that only a stream's parameter names.</summary>
        public record Filter(string Topic);

        public static class Endless
        {
            /// <summary>Server-sent events with the given status, until the client goes.</summary>
            public static async Task Write(HttpContext context, int status)
            {
                context.Response.StatusCode = status;
                context.Response.ContentType = "text/event-stream";
                try
                {
                    while (true)
                    {
                        await context.Response.WriteAsync("data: tick\n\n", context.RequestAborted);
                        await context.Response.Body.FlushAsync(context.RequestAborted);
                        await Task.Delay(50, context.RequestAborted);
                    }
                }
                catch (OperationCanceledException)
                {
                }
            }

            public static async IAsyncEnumerable<string> Ticks([EnumeratorCancellation] CancellationToken ct)
            {
                while (!ct.IsCancellationRequested)
                {
                    yield return "tick";
                    try
                    {
                        await Task.Delay(50, ct);
                    }
                    catch (OperationCanceledException)
                    {
                        yield break;
                    }
                }
            }
        }

        public sealed class EndlessResult(int status) : IActionResult
        {
            public Task ExecuteResultAsync(ActionContext context) => Endless.Write(context.HttpContext, status);
        }

        [ApiController, Route("api/streams")]
        public class StreamsController : ControllerBase
        {
            // A status the action may give it: 200, or one the operation does not declare.
            [HttpGet("ticks"), Produces("text/event-stream")]
            public Task Ticks(int code = 200) => Endless.Write(HttpContext, code);

            [HttpGet("events")]
            public ServerSentEventsResult<string> Events(CancellationToken ct) => TypedResults.ServerSentEvents(Endless.Ticks(ct));

            [HttpGet("events-later")]
            public async Task<ServerSentEventsResult<string>> EventsLater(CancellationToken ct) { await Task.Yield(); return TypedResults.ServerSentEvents(Endless.Ticks(ct)); }

            [HttpGet("events-or-none")]
            public Results<ServerSentEventsResult<string>, NotFound> EventsOrNone(CancellationToken ct) => TypedResults.ServerSentEvents(Endless.Ticks(ct));

            // A typed annotation for the stream: the type is not read.
            [HttpGet("typed"), ProducesResponseType(typeof(Tick), 200, "text/event-stream")]
            public IActionResult Typed(int code = 200) => new EndlessResult(code);

            [HttpPost("filtered"), Produces("text/event-stream")]
            public Task Filtered(Filter filter) => Endless.Write(HttpContext, 200);

            // Streams that nothing in the signature shows: generated, and never read.
            [HttpGet("hidden")]
            public Task Hidden(int code = 200) => Endless.Write(HttpContext, code);

            [HttpGet("hidden-arm"), ProducesResponseType<NotFoundInfo>(404)]
            public IActionResult HiddenArm(int code = 200) => new EndlessResult(code);

            // Several arms: a stream, a declared 404, and the catch-all case for any other status.
            [HttpGet("ticks-or-none"), Produces("text/event-stream"), ProducesResponseType(404)]
            public Task TicksOrNone(int code = 200) => Endless.Write(HttpContext, code);

            [HttpGet("numbers")]
            public async IAsyncEnumerable<int> Numbers()
            {
                for (var i = 1; i <= 3; i++)
                {
                    await Task.Yield();
                    yield return i;
                }
            }
        }

        public record NotFoundInfo(string Reason);

        [ApiController, Route("api/feed"), Produces("text/event-stream")]
        public class FeedController : ControllerBase
        {
            [HttpGet] public Task Get() => Endless.Write(HttpContext, 200);
        }
        """;

    /// <summary>
    /// #292: one operation per shape a result can have, for the helpers of the TypeScript runtime
    /// (<c>ok</c>, <c>expectStatus</c>, <c>ApiError</c>): one success form, a 204, several success forms
    /// with a kind, a declared error arm with a typed body, a file, and a body of no declared type.
    /// <c>Status</c> declares 200 and 404 and answers any status it is given. <c>Untyped</c> and
    /// <c>Bare</c> return <c>IActionResult</c>, so every 2xx is their success (ADR 0040):
    /// <c>Untyped</c> declares 404, <c>Bare</c> does not.
    /// </summary>
    public const string ResultHelpers = """
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Http.HttpResults;
        using Microsoft.AspNetCore.Mvc;

        namespace Backend;

        public sealed record Item(int Id, string Name);
        public sealed record Missing(string Code);
        public sealed record Shelf(string Label);
        public sealed record Crate(int Count);

        public static class Startup
        {
            public static void Configure(Microsoft.Extensions.DependencyInjection.IServiceCollection services)
                => Microsoft.Extensions.DependencyInjection.MvcServiceCollectionExtensions.AddControllers(services);
        }

        [ApiController, Route("api/helpers")]
        public class HelpersController : ControllerBase
        {
            [HttpGet("one")]
            public Ok<Item> One() => TypedResults.Ok(new Item(1, "one"));

            [HttpDelete("gone")]
            public NoContent Gone() => TypedResults.NoContent();

            [HttpGet("forms/{id:int}")]
            public Results<Ok<Shelf>, Ok<Crate>> Forms(int id)
                => id == 1 ? TypedResults.Ok(new Shelf("top")) : TypedResults.Ok(new Crate(3));

            [HttpGet("item/{id:int}")]
            public Results<Ok<Item>, NotFound<Missing>> Find(int id)
                => id == 1 ? TypedResults.Ok(new Item(1, "one")) : TypedResults.NotFound(new Missing("missing"));

            [HttpGet("status/{code:int}")]
            [ProducesResponseType<Missing>(404)]
            public ActionResult<Item> Status(int code) => StatusCode(code);

            [HttpGet("file")]
            public FileContentHttpResult Download() => TypedResults.File(new byte[] { 1, 2 }, "application/octet-stream", "a.bin");

            [HttpGet("unknown")]
            public IActionResult Unknown() => Ok(new { a = 1 });

            [HttpGet("untyped/{code:int}")]
            [ProducesResponseType<Missing>(404)]
            public IActionResult Untyped(int code) => code switch
            {
                200 => Ok(new Item(1, "one")),
                201 => Created("/api/helpers/item/3", new Item(3, "three")),
                202 => Accepted(new Item(2, "two")),
                204 => NoContent(),
                404 => NotFound(new Missing("missing")),
                _ => StatusCode(code),
            };

            [HttpGet("bare/{code:int}")]
            public IActionResult Bare(int code) => code switch
            {
                202 => Accepted(new Item(2, "two")),
                404 => NotFound(new Missing("missing")),
                _ => StatusCode(code),
            };
        }
        """;

    /// <summary>
    /// #269: methods whose success side has several forms and no other arm. Each returns a result
    /// (ADR 0038, addendum): forms a client tells apart by kind, forms it cannot as a union, 200
    /// and 201 with bodies of their own, and forms that may be null.
    /// </summary>
    public const string SuccessForms = """
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Http.HttpResults;
        using Microsoft.AspNetCore.Mvc;

        namespace Backend;

        public sealed record Shelf(string Label);
        public sealed record Crate(int Count);
        public sealed record Loose(string? Note);
        public sealed record Vague(string? Hint);

        public static class Startup
        {
            public static void Configure(Microsoft.Extensions.DependencyInjection.IServiceCollection services)
                => Microsoft.Extensions.DependencyInjection.MvcServiceCollectionExtensions.AddControllers(services);
        }

        [ApiController, Route("api/stock")]
        public class StockController : ControllerBase
        {
            [HttpGet("{id:int}")]
            public Results<Ok<Shelf>, Ok<Crate>> Get(int id)
                => id == 1 ? TypedResults.Ok(new Shelf("top")) : TypedResults.Ok(new Crate(3));

            [HttpGet("vague/{id:int}")]
            public Results<Ok<Loose>, Ok<Vague>> Vague(int id)
                => id == 1 ? TypedResults.Ok(new Loose("n")) : TypedResults.Ok(new Vague("h"));

            [HttpPost("{id:int}")]
            public Results<Ok<Shelf>, Created<Crate>> Store(int id)
                => id == 1 ? TypedResults.Ok(new Shelf("top")) : TypedResults.Created("/api/stock/2", new Crate(3));

            [HttpGet("maybe/{id:int}")]
            public Results<Ok<Shelf?>, Ok<Crate?>> Maybe(int id) => id switch
            {
                1 => TypedResults.Ok<Shelf?>(new Shelf("top")),
                2 => TypedResults.Ok<Crate?>(new Crate(3)),
                _ => TypedResults.Ok<Shelf?>(null),
            };

            [HttpGet("one")]
            public Ok<Shelf> One() => TypedResults.Ok(new Shelf("one"));

            // A file next to a JSON body: the arm is read as a file, its one form.
            [HttpGet("file")]
            public Results<FileContentHttpResult, Ok<Shelf>> Download() => TypedResults.File(new byte[] { 1, 2 }, "application/octet-stream");
        }
        """;

    /// <summary>
    /// #269: a success arm with a typed body next to one nobody declares (an interface is read as
    /// <c>object</c>), alone and next to another arm. Such an arm is read by its content type, and
    /// its body may be absent: an empty response arrives without one.
    /// </summary>
    public const string MixedUntyped = """
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Http.HttpResults;
        using Microsoft.AspNetCore.Mvc;

        namespace Backend;

        public interface IShape { string Name { get; } }
        public sealed record Circle(string Name, double Radius) : IShape;
        public sealed record Shelf(string Label);

        public static class Startup
        {
            public static void Configure(Microsoft.Extensions.DependencyInjection.IServiceCollection services)
                => Microsoft.Extensions.DependencyInjection.MvcServiceCollectionExtensions.AddControllers(services);
        }

        [ApiController, Route("api/mixed")]
        public class MixedController : ControllerBase
        {
            [HttpGet("alone/{id:int}")]
            public Results<Ok<Shelf>, Ok<IShape>> Alone(int id) => id switch
            {
                1 => TypedResults.Ok(new Shelf("top")),
                2 => TypedResults.Ok<IShape>(new Circle("round", 2)),
                _ => TypedResults.Ok<IShape>(null!),
            };

            [HttpGet("next/{id:int}")]
            public Results<Ok<Shelf>, Ok<IShape>, NotFound> Next(int id) => id switch
            {
                1 => TypedResults.Ok(new Shelf("top")),
                2 => TypedResults.Ok<IShape>(new Circle("round", 2)),
                3 => TypedResults.Ok<IShape>(null!),
                _ => TypedResults.NotFound(),
            };
        }
        """;

    /// <summary>
    /// #266: controllers mapped by a helper on a route group from an indexer, with no authorization in
    /// sight; <paramref name="map"/> is the code that maps the endpoints, which may call the helper.
    /// </summary>
    public static string GroupHelper(string map) => """
        using Microsoft.AspNetCore.Builder;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.AspNetCore.Routing;
        using Microsoft.Extensions.DependencyInjection;

        namespace Backend;

        public static class Startup
        {
            public static void Configure(IServiceCollection services) => services.AddControllers();

            // The test's host calls Map; of a startup class the code runs that ASP.NET Core calls: its Configure… methods.
            public static void Map(WebApplication app) => ConfigureEndpoints(app);

            private static void ConfigureEndpoints(WebApplication app)
            {
                MAP
            }
        }

        public sealed class Routes(RouteGroupBuilder group)
        {
            private RouteGroupBuilder this[int version] => group;

            public static void MapApi(RouteGroupBuilder group) => new Routes(group)[1].MapControllers();
        }

        [ApiController, Route("plain")]
        public sealed class PlainController : ControllerBase
        {
            [HttpGet] public ActionResult<string[]> Get() => new[] { "plain" };
        }
        """.Replace("MAP", map, StringComparison.Ordinal);

    /// <summary>
    /// #272: one action for each kind of value that goes into a URL (route values, a catch-all
    /// and an optional segment, query values, enums, dates, collections, query objects), one with
    /// a body, and a stream. Each answers with the values it bound, so a call and a request on
    /// the operation's URL can be compared.
    /// </summary>
    public const string OperationUrls = """
        using System.Text.Json.Serialization;
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.AspNetCore.Mvc.ModelBinding;

        namespace Backend;

        [JsonConverter(typeof(JsonStringEnumConverter))] public enum Shade { Light, Dark }
        public class Span { public int From { get; set; } public int To { get; set; } }
        public class Search
        {
            public string? Text { get; set; }
            public Shade? Shade { get; set; }
            public int[]? Ids { get; set; }
            public Span? Span { get; set; }
        }
        public class Needs { public List<int> Ids { get; init; } = null!; }
        public record Note(string Text);

        [ApiController, Route("api/Links")]
        public class LinksController : ControllerBase
        {
            [HttpGet("{id:int}/{name}")] public string[] Route(int id, string name) => [$"Route {id} {name}"];
            [HttpGet("files/{**path}")] public string[] Rest(string path) => [$"Rest {path}"];
            [HttpGet("opt/{part?}")] public string[] Optional(string? part) => [$"Optional {part ?? "-"}"];
            [HttpGet("query")]
            public string[] Query(string? text, int? count, bool? flag, Shade? shade, DateTime? at, DateOnly? day, Guid? key)
                => [$"Query {text ?? "-"} {count?.ToString() ?? "-"} {flag?.ToString() ?? "-"} {shade?.ToString() ?? "-"} {at?.ToUniversalTime().ToString("O") ?? "-"} {day?.ToString("O") ?? "-"} {key?.ToString() ?? "-"}"];
            [HttpGet("many")] public string[] Many([FromQuery] int[] ids, [FromQuery] Shade[] shades) => [$"Many {string.Join(",", ids)} {string.Join(",", shades)}"];
            [HttpGet("needed")] public string[] Needed([FromQuery, BindRequired] List<int> ids) => [$"Needed {string.Join(",", ids)}"];
            [HttpGet("needs")] public string[] NeedsAll([FromQuery] Needs needs) => [$"Needs {string.Join(",", needs.Ids)}"];
            [HttpGet("search")]
            public string[] Find([FromQuery] Search search)
                => [$"Find {search.Text ?? "-"} {search.Shade?.ToString() ?? "-"} {string.Join(",", search.Ids ?? [])} {search.Span?.From.ToString() ?? "-"}..{search.Span?.To.ToString() ?? "-"}"];
            [HttpPost("{id}/notes")] public string[] Send(int id, [FromQuery] string? tag, Note note) => [$"Send {id} {tag ?? "-"} {note.Text}"];

            /// <summary>Server-sent events: count of them, then the end.</summary>
            [HttpGet("events/{topic}"), Produces("text/event-stream")]
            public async Task Events(string topic, int count = 2)
            {
                Response.ContentType = "text/event-stream";
                for (var i = 0; i < count; i++)
                    await Response.WriteAsync($"data: {topic} {i}\n\n");
            }
        }
        """;

    /// <summary>
    /// #477, #320: what <c>T?</c> is for a value type. Without a constraint it is <c>T</c> itself
    /// (<c>Span&lt;DateOnly&gt;</c>), with <c>where T : struct</c> it is a <c>Nullable&lt;T&gt;</c>
    /// (<c>Window&lt;int&gt;</c>, and <c>Mixed&lt;T&gt;</c>, which also gets a struct of the
    /// backend), and a type argument can be nullable itself (<c>Span&lt;int?&gt;</c>). Every
    /// query and form action answers with what it bound.
    /// </summary>
    public const string NullableTypeParameters = """
        using System.ComponentModel.DataAnnotations;
        using Microsoft.AspNetCore.Builder;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.AspNetCore.Mvc.ModelBinding;
        using Microsoft.Extensions.DependencyInjection;

        namespace Backend;

        public static class Startup
        {
            public static void Configure(IServiceCollection services) => services.AddControllers();
            public static void Map(WebApplication app) { }
        }

        public enum Level { Low, High }

        public struct Money { public int Cents { get; set; } }

        public class Span<T> { public T? From { get; set; } public T? To { get; set; } }

        public class Window<T> where T : struct { public T? From { get; set; } public T? To { get; set; } }

        public class Mixed<T> where T : struct { public T? From { get; set; } public T Step { get; set; } public List<T> Steps { get; set; } = []; }

        public class Change<T> where T : struct { public T Old { get; set; } public T New { get; set; } }

        public class Nested<T> where T : struct { public Window<T>? Inner { get; set; } }

        public class Items<T> { public List<T?> All { get; set; } = []; }

        public class IntSpan : Span<int> { public string? Note { get; set; } }

        public class Limits<T> { public T Low { get; set; } = default!; public T High { get; set; } = default!; }

        public class Deep<T> where T : struct
        {
            public Limits<T> Limits { get; set; } = new();
            public Dictionary<string, List<T>> Lists { get; set; } = [];
            public List<T> Days { get; set; } = [];
            public T? Last { get; set; }
        }

        public class Counts<T> where T : struct { public Dictionary<T, int> ByKey { get; set; } = []; public T? Last { get; set; } }

        public class Index<T> where T : notnull { public Dictionary<T, int> ByKey { get; set; } = []; }

        public class Indexed<T> where T : struct { public Index<T> Index { get; set; } = new(); public T? Last { get; set; } }

        public class Lesson<T> where T : struct { public Limits<T> Limits { get; set; } = new(); public T? Last { get; set; } }

        public class Demanded<T> { [BindRequired] public T Key { get; set; } = default!; [Required] public T Size { get; set; } = default!; public string? Note { get; set; } }

        public class DemandedInt : Demanded<int?> { public int? Extra { get; set; } }

        public class Search { public Span<DateOnly>? Created { get; set; } public Span<int> Count { get; set; } = new(); }

        public abstract class SpanBase<T> : ControllerBase
        {
            [HttpGet("base")] public Span<T> Base([FromQuery] Span<T> span) => span;
        }

        [ApiController, Route("api/days")] public class DaysController : SpanBase<DateOnly>;

        [ApiController, Route("api/spans")]
        public class SpansController : ControllerBase
        {
            [HttpGet("days")] public Span<DateOnly> Days([FromQuery] Span<DateOnly> span) => span;
            [HttpGet("texts")] public Span<string> Texts([FromQuery] Span<string> span) => span;
            [HttpGet("numbers")] public Span<int?> Numbers([FromQuery] Span<int?> span) => span;
            [HttpGet("levels")] public Span<Level> Levels([FromQuery] Span<Level> span) => span;
            [HttpGet("window")] public Window<DateOnly> Window([FromQuery] Window<DateOnly> span) => span;
            [HttpGet("mixed")] public Mixed<int> Mixed([FromQuery] Mixed<int> span) => span;
            [HttpGet("items")] public Items<int> Items([FromQuery] Items<int> span) => span;
            [HttpGet("inherited")] public IntSpan Inherited([FromQuery] IntSpan span) => span;
            [HttpGet("demanded-numbers")] public Demanded<int?> DemandedNumbers([FromQuery] Demanded<int?> span) => span;
            [HttpGet("demanded-levels")] public Demanded<Level?> DemandedLevels([FromQuery] Demanded<Level?> span) => span;
            [HttpGet("demanded-texts")] public Demanded<string?> DemandedTexts([FromQuery] Demanded<string?> span) => span;
            [HttpGet("demanded-days")] public Demanded<DateOnly> DemandedDays([FromQuery] Demanded<DateOnly> span) => span;
            [HttpGet("demanded-int")] public DemandedInt DemandedInt([FromQuery] DemandedInt span) => span;
            [HttpPost("demanded-form")] public Demanded<int?> DemandedForm([FromForm] Demanded<int?> span) => span;
            [HttpGet("search")] public Search Search([FromQuery] Search search) => search;
            [HttpPost("form")] public Search Form([FromForm] Search search) => search;
            [HttpPost("json-numbers")] public Span<int?> JsonNumbers(Span<int?> span) => span;
            [HttpPost("json-texts")] public List<Span<string?>> JsonTexts(List<Span<string?>> spans) => spans;
            [HttpPost("json-window")] public Window<int> JsonWindow(Window<int> span) => span;
            [HttpPost("json-money")] public Mixed<Money> JsonMoney(Mixed<Money> span) => span;
            [HttpPost("json-mixed")] public Mixed<int> JsonMixed(Mixed<int> span) => span;
            [HttpPost("json-change")] public Change<int> JsonChange(Change<int> change) => change;
            [HttpPost("json-nested")] public Nested<int> JsonNested(Nested<int> nested) => nested;
            [HttpGet("deep")] public Deep<DateOnly> Deep([FromQuery] Deep<DateOnly> deep) => deep;
            [HttpPost("deep-form")] public Deep<DateOnly> DeepForm([FromForm] Deep<DateOnly> deep) => deep;
            [HttpGet("deep-money")] public Deep<Money> DeepMoney() => new();
            [HttpGet("counts")] public Counts<DateOnly> Counts([FromQuery] Counts<DateOnly> counts) => counts;
            [HttpGet("counts-weekdays")] public Counts<DayOfWeek> CountsOfWeekdays() => new();
            [HttpGet("indexed")] public Indexed<Level> Indexed() => new() { Index = new() { ByKey = { [Level.High] = 2 } }, Last = Level.High };
            [HttpGet("indexed-weekdays")] public Indexed<DayOfWeek> IndexedByWeekdays() => new();
            [HttpGet("lesson")] public Lesson<DateOnly> Lesson([FromQuery] Lesson<DateOnly> lesson) => lesson;
            [HttpGet("lesson-weekdays")] public Lesson<DayOfWeek> LessonOfWeekdays() => new();
        }
        """;

    /// <summary>
    /// #337: bodies a request may leave out, and bodies it has to have, with and without
    /// <c>[ApiController]</c> and nullable annotations. Every action answers with the body that
    /// arrived, <c>none</c> for a null, and the content type of the request.
    /// </summary>
    public const string OptionalBodies = """
        using System.ComponentModel.DataAnnotations;
        using System.Text.Json;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.AspNetCore.Mvc.ModelBinding;

        namespace Backend;

        public sealed record LanternDraft(string Name, int Height);
        public sealed record Filter(int? Shade = null);
        public struct Spot { public int X { get; set; } }
        public enum Glow { Dim, Bright }

        public abstract class Answering : ControllerBase
        {
            protected string[] Say(object? body, string more = "")
                => [$"{(body is null ? "none" : JsonSerializer.Serialize(body))} [{Request.ContentType ?? "no type"}]{more}{(ModelState.IsValid ? "" : " invalid")}"];
        }

        [ApiController, Route("lanterns")]
        public sealed class LanternsController : Answering
        {
            [HttpPost("{id:int}/poke")] public string[] Poke(int id, [FromBody] LanternDraft? wish) => Say(wish, $" {id}");
            [HttpPut("{id:int}")] public string[] Change(int id, LanternDraft? wish) => Say(wish, $" {id}");
            [HttpPatch("{id:int}")] public string[] Mend(int id, LanternDraft? wish = null) => Say(wish, $" {id}");
            [HttpDelete("{id:int}")] public string[] Drop(int id, [FromBody] LanternDraft? wish) => Say(wish, $" {id}");
            [HttpGet("search")] public string[] Search(LanternDraft? wish) => Say(wish);

            [HttpPost("number")] public string[] Number([FromBody] int? wish) => Say(wish);
            [HttpPost("spot")] public string[] Spotted([FromBody] Spot? wish) => Say(wish);
            [HttpPost("glow")] public string[] Glowing([FromBody] Glow? wish) => Say(wish);
            [HttpPost("switch")] public string[] Switch([FromBody] bool? wish) => Say(wish);
            [HttpPost("text")] public string[] Text([FromBody] string? wish) => Say(wish);
            [HttpPost("list")] public string[] Numbers([FromBody] List<int>? wish) => Say(wish);
            [HttpPost("any")] public string[] Any([FromBody] JsonElement? wish) => Say(wish);

            // A C# default: the action gets it where there is no body.
            [HttpPost("five")] public string[] Five([FromBody] int wish = 5) => Say(wish);
            [HttpPost("forgiven")] public string[] Forgiven([FromBody] LanternDraft wish = null!) => Say(wish);

            // The attributes.
            [HttpPost("bound")] public string[] Bound([FromBody, BindRequired] LanternDraft? wish) => Say(wish);
            [HttpPost("allowed-number")] public string[] AllowedNumber([FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] int wish) => Say(wish);
            [HttpPost("allowed")] public string[] Allowed([FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] LanternDraft wish) => Say(wish);
            [HttpPost("refused")] public string[] Refused([FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Disallow)] LanternDraft? wish) => Say(wish);
            [HttpPost("needed")] public string[] Needed([FromBody, Required] LanternDraft? wish = null) => Say(wish);
            [HttpPost("strict")] public string[] Strict([FromBody] LanternDraft wish) => Say(wish);
            [HttpPost("strict-number")] public string[] StrictNumber([FromBody] int wish) => Say(wish);

            // Next to parameters of every kind, required ones and optional ones.
            [HttpPost("{id:int}/order/{part?}")]
            public string[] Order(
                int id, [FromBody] LanternDraft? wish, [FromQuery] Filter filter, int count, [FromHeader(Name = "X-Key")] string key,
                string? part = null, int page = 1, [FromHeader(Name = "X-Trace")] string? trace = null)
                => Say(wish, $" {id} {filter.Shade} {count} {key} {part} {page} {trace}");
            [HttpPost("{id:int}/later/{part?}")]
            public string[] Later(int id, [FromBody] LanternDraft? wish, string? part = null, int page = 1, [FromHeader(Name = "X-Trace")] string? trace = null)
                => Say(wish, $" {id} {part} {page} {trace}");

            // Queries of TanStack Query, the body before a required value and alone.
            [HttpPost("find"), SignWeave.ClientQuery] public string[] Find([FromBody] LanternDraft? wish) => Say(wish);
            [HttpPost("seek"), SignWeave.ClientQuery] public string[] Seek([FromBody] LanternDraft? wish, int count) => Say(wish, $" {count}");

            // One route, told apart by the content type: without one, the request reaches neither.
            [HttpPost("told-apart"), Consumes("application/json")] public string[] AsJson([FromBody] LanternDraft? wish) => Say(wish);
            [HttpPost("told-apart"), Consumes("text/plain")] public string[] AsText() => ["text"];
            [HttpPost("fallback"), Consumes("application/json")] public string[] Save([FromBody] LanternDraft? wish) => Say(wish);
            [HttpPost("fallback")] public string[] Reset() => ["reset"];
            [HttpPost("json-only"), Consumes("application/json")] public string[] JsonOnly([FromBody] LanternDraft? wish) => Say(wish);
        }

        [Route("plain")]
        public sealed class PlainController : Answering
        {
            [HttpPost("poke")] public string[] Poke([FromBody] LanternDraft? wish) => Say(wish);
            [HttpPost("strict")] public string[] Strict([FromBody] LanternDraft wish) => Say(wish);
            [HttpPost("needed")] public string[] Needed([FromBody, Required] LanternDraft? wish) => Say(wish);
        }

        public abstract class Base<T> : Answering
        {
            [HttpPost("maybe")] public string[] Maybe([FromBody] T? wish) => Say(wish);
            [HttpPost("exact")] public string[] Exact([FromBody] T wish) => Say(wish);
        }
        [ApiController, Route("of-int")] public sealed class OfIntController : Base<int> { }
        [ApiController, Route("of-draft")] public sealed class OfDraftController : Base<LanternDraft> { }
        [ApiController, Route("of-maybe-draft")] public sealed class OfMaybeDraftController : Base<LanternDraft?> { }

        public abstract class Top : Answering
        {
            [HttpPost("refused")] public virtual string[] Refused([FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Disallow)] LanternDraft? wish) => Say(wish);
            [HttpPost("allowed-number")] public virtual string[] AllowedNumber([FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] int wish) => Say(wish);
            [HttpPost("needed")] public virtual string[] Needed([FromBody, Required] LanternDraft? wish) => Say(wish);
        }
        [ApiController, Route("overriding")] public sealed class OverridingController : Top
        {
            public override string[] Refused(LanternDraft? wish) => Say(wish);
            public override string[] AllowedNumber(int wish) => Say(wish);
            public override string[] Needed(LanternDraft? wish) => Say(wish);
        }

        #nullable disable
        [ApiController, Route("old")]
        public sealed class OldController : Answering
        {
            [HttpPost("poke")] public string[] Poke([FromBody] LanternDraft wish) => Say(wish);
            [HttpPost("defaulted")] public string[] Defaulted([FromBody] LanternDraft wish = null) => Say(wish);
            [HttpPost("allowed")] public string[] Allowed([FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] LanternDraft wish) => Say(wish);
            [HttpPost("number")] public string[] Number([FromBody] int? wish) => Say(wish);
        }
        """;

    /// <summary>
    /// Query and form objects whose class overrides a member of its base, or hides it with
    /// <c>new</c>: model binding sees the one of the class, with the attributes an override
    /// inherits, and never what it hides. Every action answers with what it bound.
    /// </summary>
    public const string OverriddenMembers = """
        using System.ComponentModel.DataAnnotations;
        using Microsoft.AspNetCore.Builder;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.AspNetCore.Mvc.ModelBinding;
        using Microsoft.Extensions.DependencyInjection;

        namespace Backend;

        public static class Startup
        {
            public static void Configure(IServiceCollection services) => services.AddControllers();
            public static void Map(WebApplication app) { }
        }

        public class Tenancy { [BindRequired] public virtual int? Tenant { get; set; } [BindNever] public virtual int? Secret { get; set; } public string? Note { get; set; } }
        public class UserTenancy : Tenancy { public override int? Tenant { get; set; } public override int? Secret { get; set; } public int? Id { get; set; } }
        public class TeamTenancy : UserTenancy { public override int? Tenant { get; set; } public int? Team { get; set; } }

        public abstract class Period { [Required] public abstract DateOnly? From { get; set; } public abstract DateOnly? To { get; set; } }
        public class OrderPeriod : Period { public override DateOnly? From { get; set; } public override DateOnly? To { get; set; } }

        public class Sized { public virtual int? Size { get; set; } }
        public class Measured : Sized { [BindRequired] public override int? Size { get; set; } }

        public class Keyed { [BindRequired] public int? Key { get; set; } public string? Text { get; set; } }
        public class Loose : Keyed { public new int? Key { get; set; } }
        public class Looser : Loose { public int? More { get; set; } }
        public class Worded : Keyed { public new string? Key { get; set; } }

        public class Named { [FromQuery(Name = "q")] public virtual string? Search { get; set; } }
        public class Renamed : Named { public override string? Search { get; set; } }

        public class Report { public UserTenancy? User { get; set; } public Loose? Loose { get; set; } }

        // Hidden by a member of another type: a derived object, a value over an object.
        public class Words { public string? Text { get; set; } }
        public class OrderWords : Words { public int? Customer { get; set; } }
        public class Search { public Words? Filter { get; set; } public int? Size { get; set; } }
        public class OrderSearch : Search { public new OrderWords? Filter { get; set; } }
        public class PriceSearch : Search { public new decimal? Filter { get; set; } }

        // A demanded member of the base that the class does not bind.
        public class Paging { [BindRequired] public int? Size { get; set; } public int? Page { get; set; } }
        public class FixedPaging : Paging { public new int Size { get; } = 50; }
        public class Rented { [BindRequired] public virtual int? Tenant { get; set; } public int? Room { get; set; } }
        public class Owned : Rented { [BindNever] public override int? Tenant { get; set; } }

        // A member that is read from one text.
        public record Money(decimal Amount, string Currency) : IParsable<Money>
        {
            public static Money Parse(string s, IFormatProvider? provider) => TryParse(s, provider, out var money) ? money : throw new FormatException();
            public static bool TryParse(string? s, IFormatProvider? provider, out Money result)
            {
                var parts = (s ?? "").Split(' ');
                result = new Money(parts.Length == 2 && decimal.TryParse(parts[0], System.Globalization.CultureInfo.InvariantCulture, out var amount) ? amount : 0, parts[^1]);
                return parts.Length == 2;
            }
        }
        public class Offer { public virtual Money? Price { get; set; } }
        public class Deal : Offer { [BindRequired] public override Money? Price { get; set; } }
        public class Fixed { [BindRequired] public virtual Money? Price { get; set; } }
        public class Negotiable : Fixed { [BindingBehavior(BindingBehavior.Optional)] public override Money? Price { get; set; } }
        public class Labelled { public string? Price { get; set; } public string? Note { get; set; } }
        public class Priced : Labelled { public new Money? Price { get; set; } }

        // A source of its own on the override; a constructor in front of an abstract member.
        public class Traced { [FromHeader(Name = "trace")] public virtual string? Trace { get; set; } }
        public class Queried : Traced { [FromQuery] public override string? Trace { get; set; } }
        public abstract record Row { [BindRequired] public abstract int? Key { get; init; } }
        public record Line(int? Key) : Row { public override int? Key { get; init; } = Key; }

        // The class demands a member its base has without a demand; a client name on one of the two.
        public class Lax { public int? Level { get; set; } }
        [BindRequired] public class Strict : Lax { public int? Id { get; set; } }
        public class Leased { [SignWeave.ClientRename("Renter")] public virtual int? Tenant { get; set; } public virtual int? Floor { get; set; } }
        public class Sublet : Leased { public override int? Tenant { get; set; } [SignWeave.ClientRename("Storey")] public override int? Floor { get; set; } }

        // In JSON: what the serializer writes and reads is the member of the class as well.
        public class Envelope { public object? Data { get; set; } public int Code { get; set; } }
        public class Envelope<T> : Envelope { public new T? Data { get; set; } }
        public enum Tint { Red, Green }
        public class Reading { public int Count { get; set; } public virtual Tint Tint { get; set; } }
        [System.Text.Json.Serialization.JsonNumberHandling(System.Text.Json.Serialization.JsonNumberHandling.WriteAsString | System.Text.Json.Serialization.JsonNumberHandling.AllowReadingFromString)]
        public class Written : Reading { [System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter))] public override Tint Tint { get; set; } }

        // Under another name in JSON than the base's: both are on the wire.
        public class Titled { public string Name { get; set; } = "base"; public int Rank { get; set; } = 3; }
        public class Retitled : Titled { [System.Text.Json.Serialization.JsonPropertyName("full_name")] public new string? Name { get; set; } = "mine"; }
        public class Reissued : Retitled { public string? Extra { get; set; } }
        public class Raw { [System.Text.Json.Serialization.JsonPropertyName("raw")] public object? Data { get; set; } }
        public class Raw<T> : Raw { public new T? Data { get; set; } }

        // Another default and another demand in a body; two generic levels with the member.
        public class Listing { public virtual int Size { get; set; } = 20; public virtual string? Order { get; set; } public virtual bool Open { get; set; } = false; }
        public class LongListing : Listing { public override int Size { get; set; } = 100; public override bool Open { get; set; } = true; }
        public class OrderedListing : Listing { [Required] public override string? Order { get; set; } }
        public class Quota { public int? Limit { get; set; } = 5; public virtual int Count { get; set; } }
        public class OrderQuota : Quota { public override int Count { get; set; } = 3; }
        public class Numbered { public int Key { get; set; } = 91; }
        public class Renumbered : Numbered { [System.Text.Json.Serialization.JsonPropertyName("k")] public new int? Key { get; set; } }
        public class OneOf<T> { public T? Value { get; set; } public int Page { get; set; } = 1; }
        public class ManyOf<T> : OneOf<T> { public new T[]? Value { get; set; } }
        public class Ids : ManyOf<int>;

        [ApiController, Route("api/members")]
        public class MembersController : ControllerBase
        {
            [HttpGet("tenancy")] public object Tenancy([FromQuery] Tenancy bound) => bound;
            [HttpGet("user")] public object UserTenancy([FromQuery] UserTenancy bound) => bound;
            [HttpGet("team")] public object TeamTenancy([FromQuery] TeamTenancy bound) => bound;
            [HttpGet("period")] public object Period([FromQuery] OrderPeriod bound) => bound;
            [HttpGet("sized")] public object Sized([FromQuery] Sized bound) => bound;
            [HttpGet("measured")] public object Measured([FromQuery] Measured bound) => bound;
            [HttpGet("keyed")] public object Keyed([FromQuery] Keyed bound) => bound;
            [HttpGet("loose")] public object Loose([FromQuery] Loose bound) => bound;
            [HttpGet("looser")] public object Looser([FromQuery] Looser bound) => bound;
            [HttpGet("worded")] public object Worded([FromQuery] Worded bound) => bound;
            [HttpGet("renamed")] public object Renamed([FromQuery] Renamed bound) => bound;
            [HttpPost("user-form")] public object UserForm([FromForm] UserTenancy bound) => bound;
            [HttpPost("period-form")] public object PeriodForm([FromForm] OrderPeriod bound) => bound;
            [HttpPost("measured-form")] public object MeasuredForm([FromForm] Measured bound) => bound;
            [HttpPost("loose-form")] public object LooseForm([FromForm] Loose bound) => bound;
            [HttpPost("worded-form")] public object WordedForm([FromForm] Worded bound) => bound;
            [HttpPost("report-form")] public object ReportForm([FromForm] Report bound) => bound;

            [HttpGet("search")] public object Search([FromQuery] Search bound) => bound;
            [HttpGet("order-search")] public object OrderSearch([FromQuery] OrderSearch bound) => bound;
            [HttpGet("price-search")] public object PriceSearch([FromQuery] PriceSearch bound) => bound;
            [HttpGet("paging")] public object Paging([FromQuery] Paging bound) => bound;
            [HttpGet("fixed-paging")] public object FixedPaging([FromQuery] FixedPaging bound) => bound;
            [HttpGet("owned")] public object Owned([FromQuery] Owned bound) => bound;
            [HttpGet("deal")] public object Deal([FromQuery] Deal bound) => bound;
            [HttpGet("negotiable")] public object Negotiable([FromQuery] Negotiable bound) => bound;
            [HttpGet("priced")] public object Priced([FromQuery] Priced bound) => bound;
            [HttpGet("queried")] public object Queried([FromQuery] Queried bound) => bound;
            [HttpGet("line")] public object Line([FromQuery] Line bound) => bound;
            [HttpPost("line-form")] public object LineForm([FromForm] Line bound) => bound;
            [HttpGet("lax")] public object Lax([FromQuery] Lax bound) => bound;
            [HttpGet("strict")] public object Strict([FromQuery] Strict bound) => bound;
            [HttpGet("sublet")] public object Sublet([FromQuery] Sublet bound) => bound;
            [HttpPost("envelope")] public Envelope<Line> Envelope([FromBody] Envelope<Line> body) => new() { Data = body.Data, Code = body.Code + 1 };
            [HttpPost("reading")] public Reading Reading([FromBody] Reading body) => body;
            [HttpPost("written")] public Written Written([FromBody] Written body) => body;
            [HttpGet("retitled")] public Retitled Retitled() => new();
            [HttpPost("reissued")] public Reissued Reissued([FromBody] Reissued body) => body;
            [HttpPost("raw")] public Raw<object> Raw([FromBody] Raw<object> body) => body;
            [HttpPost("listing")] public Listing Listing([FromBody] Listing body) => body;
            [HttpPost("long-listing")] public LongListing LongListing([FromBody] LongListing body) => body;
            [HttpPost("ordered-listing")] public OrderedListing OrderedListing([FromBody] OrderedListing body) => body;
            [HttpPost("order-quota")] public OrderQuota OrderQuota([FromBody] OrderQuota body) => body;
            [HttpPost("renumbered")] public Renumbered Renumbered([FromBody] Renumbered body) => body;
            [HttpGet("ids")] public object Ids([FromQuery] Ids bound) => bound;
            [HttpPost("ids-body")] public Ids IdsBody([FromBody] Ids body) => body;
        }
        """;

    /// <summary>
    /// #301: generic types with a nullable member of their type parameter, used with value types
    /// and with a reference type, also where the server puts its own value into the member
    /// (<c>Seeded&lt;T&gt;</c>); generic types that do not use their type parameter, or use it
    /// only in a map, in extension data or in another generic type; a hub that takes them.
    /// </summary>
    public const string GenericMembers = """
        using System.Text.Json;
        using System.Text.Json.Serialization;
        using Microsoft.AspNetCore.Builder;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.AspNetCore.SignalR;
        using Microsoft.Extensions.DependencyInjection;

        namespace Backend;

        public static class Startup
        {
            public static void Configure(IServiceCollection services)
            {
                services.AddControllers();
                services.AddSignalR();
            }

            public static void Map(WebApplication app) => app.MapHub<GenericHub>("/hubs/generic");
        }

        public class Box<T>
        {
            public T? Value { get; set; }
        }

        // Without the key the server has its own value: 7 for an int, true for a bool.
        public class Seeded<T>
        {
            public Seeded()
            {
                if (typeof(T) == typeof(int))
                    Value = (T)(object)7;
                else if (typeof(T) == typeof(bool))
                    Value = (T)(object)true;
            }

            public T? Value { get; set; }
        }

        // A member of the type parameter before another member.
        public class Pair<T>
        {
            public T? First { get; set; }
            public string? Note { get; set; }
        }

        public class Marker<T>
        {
            public string Label { get; set; } = "";
        }

        // T only in what the server writes: the request shape does not use it.
        public class Tagged<T>
        {
            public string Label { get; set; } = "";
            public T? Last => default;
        }

        // T only in a map's value, in a map's key (a string in TypeScript), in extension data,
        // and as the argument of another generic type.
        public class Valued<T>
        {
            public Dictionary<string, T> Items { get; set; } = new();
        }

        public class Keyed<T>
        {
            public Dictionary<T, string> Items { get; set; } = new();
        }

        public class Open<T>
        {
            public string Label { get; set; } = "";

            [JsonExtensionData] public Dictionary<string, T>? Rest { get; set; }
        }

        public class Wrap<T>
        {
            public Marker<T> Inner { get; set; } = new();
        }

        // T is not used, and its name with an underscore is taken.
        public class Clash<T, _T>
        {
            public _T? Value { get; set; }
        }

        [ApiController, Route("api/box")]
        public class BoxController : ControllerBase
        {
            [HttpPost("number")] public Box<int> Number(Box<int> box) => box;
            [HttpPost("flag")] public Box<bool> Flag(Box<bool> box) => box;
            [HttpPost("text")] public Box<string> Text(Box<string> box) => box;
            [HttpPost("seeded-number")] public Seeded<int> SeededNumber(Seeded<int> seeded) => seeded;
            [HttpPost("seeded-flag")] public Seeded<bool> SeededFlag(Seeded<bool> seeded) => seeded;
            [HttpPost("pair")] public Pair<int> Pair(Pair<int> pair) => pair;
            [HttpGet("number")] public Box<int> ReadNumber() => new() { Value = 7 };
            [HttpGet("text")] public Box<string> ReadText() => new();
            [HttpPost("marker")] public Marker<int> Mark(Marker<int> marker) => marker;
            [HttpPost("tagged")] public Tagged<int> Tag(Tagged<int> tagged) => tagged;
            [HttpPost("valued")] public Valued<int> Value(Valued<int> valued) => valued;
            [HttpPost("keyed")] public Keyed<int> Key(Keyed<int> keyed) => keyed;
            [HttpPost("open")] public Open<JsonElement> Open(Open<JsonElement> open) => open;
            [HttpPost("wrap")] public Wrap<int> Wrap(Wrap<int> wrap) => wrap;
            [HttpPost("clash")] public Clash<string, int> Clash(Clash<string, int> clash) => clash;
        }

        public class GenericHub : Hub
        {
            public Box<int> SendNumber(Box<int> box) => box;
            public Seeded<int> SendSeeded(Seeded<int> seeded) => seeded;
            public Box<string> SendText(Box<string> box) => box;
        }
        """;

    /// <summary>
    /// #313: controllers and a hub whose clients have a name of the root client's in some
    /// project: <c>Shop</c> (<c>ShopController</c>), <c>Orders</c> (<c>OrdersController</c>, and
    /// <c>OrdersApiController</c> for the next name), <c>Basket</c> (<c>IBasketController</c>, whose
    /// client is <c>IBasketClient</c>, the façade's interface), <c>ChatHub</c> (the hub
    /// <c>ChatHub</c>), and <c>my-shop</c> (<c>MyShopController</c>, in another case). The hub's
    /// client and <c>ChatHubController</c>'s have one name in every project.
    /// </summary>
    public const string RootNames = """
        using Microsoft.AspNetCore.Builder;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.AspNetCore.SignalR;
        using Microsoft.Extensions.DependencyInjection;

        namespace Backend;

        public static class Startup
        {
            public static void Configure(IServiceCollection services)
            {
                services.AddControllers();
                services.AddSignalR();
            }

            public static void Map(WebApplication app) => app.MapHub<ChatHub>("/hubs/chat");
        }

        [ApiController, Route("api/shop")]
        public class ShopController : ControllerBase
        {
            [HttpGet] public string[] List() => ["Shop.List"];
        }

        [ApiController, Route("api/orders")]
        public class OrdersController : ControllerBase
        {
            [HttpGet] public string[] List() => ["Orders.List"];
        }

        [ApiController, Route("api/orders-api")]
        public class OrdersApiController : ControllerBase
        {
            [HttpGet] public string[] List() => ["OrdersApi.List"];
        }

        [ApiController, Route("api/basket")]
        public class IBasketController : ControllerBase
        {
            [HttpGet] public string[] List() => ["IBasket.List"];
        }

        [ApiController, Route("api/my-shop")]
        public class MyShopController : ControllerBase
        {
            [HttpGet] public string[] List() => ["MyShop.List"];
        }

        [ApiController, Route("api/chat")]
        public class ChatHubController : ControllerBase
        {
            [HttpGet] public string[] List() => ["ChatHub.List"];
        }

        public class ChatHub : Hub
        {
            public string Ping() => "pong";
        }
        """;

    /// <summary>
    /// #313: a controller whose client class has the name of a hub client's interface.
    /// <c>IChatHubController</c>'s client is <c>IChatHubClient</c>; the hub <c>ChatHub</c>'s client
    /// is <c>ChatHubClient</c>, and its interface is <c>IChatHubClient</c> too.
    /// </summary>
    public const string InterfaceClash = """
        using Microsoft.AspNetCore.Builder;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.AspNetCore.SignalR;
        using Microsoft.Extensions.DependencyInjection;

        namespace Backend;

        public static class Startup
        {
            public static void Configure(IServiceCollection services)
            {
                services.AddControllers();
                services.AddSignalR();
            }

            public static void Map(WebApplication app) => app.MapHub<ChatHub>("/hubs/chat");
        }

        [ApiController, Route("api/chat")]
        public class IChatHubController : ControllerBase
        {
            [HttpGet] public string[] List() => ["IChatHub.List"];
        }

        public class ChatHub : Hub
        {
            public string Ping() => "pong";
        }
        """;

    /// <summary>
    /// #315: members of a query object and a form object whose type parses itself: alone, in a
    /// list, in a dictionary, inside an object, demanded by the server, and one whose converter
    /// only its base class declares. Each action answers what model binding read.
    /// </summary>
    public const string TextMembers = """
        using System.ComponentModel;
        using System.ComponentModel.DataAnnotations;
        using System.Diagnostics.CodeAnalysis;
        using System.Globalization;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.AspNetCore.Mvc.ModelBinding;

        namespace Backend;

        public sealed class Span : IParsable<Span>
        {
            public int From { get; set; }
            public int To { get; set; }
            public static Span Parse(string s, IFormatProvider? provider) => TryParse(s, provider, out var r) ? r : throw new FormatException();
            public static bool TryParse([NotNullWhen(true)] string? s, IFormatProvider? provider, [MaybeNullWhen(false)] out Span result)
            {
                result = null;
                if (s?.Split('-') is not [var from, var to] || !int.TryParse(from, out var f) || !int.TryParse(to, out var t))
                    return false;
                result = new Span { From = f, To = t };
                return true;
            }
            public override string ToString() => $"{From}~{To}";
            public override bool Equals(object? obj) => obj is Span other && other.From == From && other.To == To;
            public override int GetHashCode() => HashCode.Combine(From, To);
        }
        public readonly record struct Pair(int A, int B) : IParsable<Pair>
        {
            public static Pair Parse(string s, IFormatProvider? provider) => TryParse(s, provider, out var r) ? r : throw new FormatException();
            public static bool TryParse([NotNullWhen(true)] string? s, IFormatProvider? provider, out Pair result)
            {
                result = default;
                if (s?.Split('-') is not [var a, var b] || !int.TryParse(a, out var x) || !int.TryParse(b, out var y))
                    return false;
                result = new Pair(x, y);
                return true;
            }
            public override string ToString() => $"{A}~{B}";
        }

        // A converter that only the base class declares: earlier versions sent the member as an object.
        public sealed class LabelConverter : TypeConverter
        {
            public override bool CanConvertFrom(ITypeDescriptorContext? context, Type sourceType) => sourceType == typeof(string);
            public override object? ConvertFrom(ITypeDescriptorContext? context, CultureInfo? culture, object value) => new Label { Text = (string)value };
        }
        [TypeConverter(typeof(LabelConverter))] public class LabelBase { public string Text { get; set; } = ""; }
        public sealed class Label : LabelBase { }

        public sealed class Inner { public Span? S { get; set; } }
        public sealed class Query
        {
            public int Page { get; set; }
            public Span? S { get; set; }
            public Pair P { get; set; }
            public Label? L { get; set; }
            public Inner In { get; set; } = new();
            public List<Span>? List { get; set; }
            public Span[]? Array { get; set; }
            public Span? Fixed { get; } = new() { From = 0, To = 0 };
            public override string ToString()
                => $"{Page} {S?.ToString() ?? "null"} {P} {L?.Text ?? "null"} {In.S?.ToString() ?? "null"} ({J(List)}) ({J(Array)}) {Fixed}";
            private static string J(IEnumerable<Span>? items) => string.Join(",", items ?? []);
        }
        public sealed class Maps
        {
            public Dictionary<string, Span>? Values { get; set; }
            public Dictionary<Span, string>? Keys { get; set; }
            public override string ToString()
                => $"({string.Join(",", (Values ?? []).Select(p => p.Key + "=" + p.Value))}) ({string.Join(",", (Keys ?? []).Select(p => p.Key + "=" + p.Value))})";
        }
        public sealed class Demands
        {
            [BindRequired] public Span? Bound { get; set; }
            [Required] public Span? Marked { get; set; }
            public Span Plain { get; set; }
            public Span? Free { get; set; }
            public string? Name { get; set; }
            public override string ToString() => $"{Bound} {Marked} {Plain} {Free?.ToString() ?? "null"} {Name ?? "null"}";
        }
        public sealed record Positional(int Page, Span? S, int Size = 10);
        // A JSON body as well: the record keeps its objects, and a query sends their texts.
        public sealed class Mixed
        {
            public Span? S { get; set; }
            public List<Span>? List { get; set; }
            public Dictionary<string, Span>? Map { get; set; }
            public override string ToString()
                => $"{S?.ToString() ?? "null"} ({string.Join(",", (IEnumerable<Span>?)List ?? [])}) ({string.Join(",", (Map ?? []).Select(p => p.Key + "=" + p.Value))})";
        }
        public sealed class Upload
        {
            public Span? S { get; set; }
            public List<Span>? List { get; set; }
            public Inner In { get; set; } = new();
            public string? Note { get; set; }
            public override string ToString() => $"{S?.ToString() ?? "null"} ({string.Join(",", (IEnumerable<Span>?)List ?? [])}) {In.S?.ToString() ?? "null"} {Note ?? "null"}";
        }

        [ApiController, Route("api/text")]
        public class TextController : ControllerBase
        {
            [HttpGet("query")] public string[] Find([FromQuery] Query q) => [q.ToString()];
            [HttpGet("maps")] public string[] FindMaps([FromQuery] Maps m) => [m.ToString()];
            [HttpGet("demands")] public string[] FindDemands([FromQuery] Demands d) => [d.ToString()];
            [HttpGet("positional")] public string[] FindPositional([FromQuery] Positional p) => [$"{p.Page} {p.S?.ToString() ?? "null"} {p.Size}"];
            [HttpPost("upload")] public string[] Save([FromForm] Upload u) => [u.ToString()];
            [HttpGet("mixed")] public string[] FindMixed([FromQuery] Mixed m) => [m.ToString()];
            [HttpPost("mixed")] public string[] SaveMixed([FromBody] Mixed m) => [m.ToString()];
        }
        """;

    /// <summary>
    /// #361: what <c>RouteOptions</c> changes. <c>Links</c> answers the link the framework writes
    /// to <c>Beacons</c>, with a value for its query. The options are set by the test's host.
    /// </summary>
    public const string RouteOptionLinks = """
        using Microsoft.AspNetCore.Mvc;

        namespace Backend;

        [ApiController, Route("Api/[controller]")]
        public class SignalsController : ControllerBase
        {
            [HttpGet("{Id}/Beacons")] public string[] Beacons(int id, [FromQuery] string? filter) => [$"Beacons {id} {filter}"];
            [HttpGet("Links")] public string[] Links() => [Url.Action("Beacons", "Signals", new { id = 5, filter = "Red" })!];
        }
        """;

    /// <summary>
    /// #361: <see cref="RouteOptionLinks"/> with <c>LowercaseUrls</c> set in its own startup code,
    /// the literal form the extractor reads.
    /// </summary>
    public const string LowercaseUrlsInStartup = """
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.AspNetCore.Routing;
        using Microsoft.Extensions.DependencyInjection;

        namespace Backend;

        public static class Startup
        {
            public static void Configure(IServiceCollection services) => ConfigureServices(services);

            // A method ASP.NET Core calls by convention is code that runs.
            private static void ConfigureServices(IServiceCollection services) => services.Configure<RouteOptions>(o => o.LowercaseUrls = true);
        }

        [ApiController, Route("Api/[controller]")]
        public class SignalsController : ControllerBase
        {
            [HttpGet("{Id}/Beacons")] public string[] Beacons(int id, [FromQuery] string? filter) => [$"Beacons {id} {filter}"];
            [HttpGet("Links")] public string[] Links() => [Url.Action("Beacons", "Signals", new { id = 5, filter = "Red" })!];
        }
        """;
}
