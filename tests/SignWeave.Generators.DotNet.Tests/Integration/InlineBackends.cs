namespace SignWeave.Tests.Backends;

/// <summary>
/// The sources of the backends that tests host with <see cref="InlineBackend"/> and generate both
/// client families from. Every action answers a JSON array with one string that says which
/// action ran and what it was given.
/// </summary>
internal static class InlineBackends
{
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
}
