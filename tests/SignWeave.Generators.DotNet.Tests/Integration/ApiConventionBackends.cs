namespace SignWeave.Tests.Backends;

/// <summary>
/// #307: backends whose actions get their responses from API conventions
/// (<c>[ApiConventionType]</c>, <c>[ApiConventionMethod]</c>). <c>ApiConventionTests</c> asks a
/// real ApiExplorer what each action declares and compares it with what the extractor reads; the
/// client tests call the hosted backends.
/// </summary>
internal static class ApiConventionBackends
{
    /// <summary>The types the backends share.</summary>
    private const string Types = """
        public record Item(int Id);
        public record Receipt(string Number);
        public record ErrorInfo(string Code);
        """;

    /// <summary>
    /// Conventions of the backend's own, read from source: a prefix of the method name, an exact
    /// name, a suffix, a parameter type that must be assignable, a params array, a typed status.
    /// </summary>
    private const string OwnConventions = """
        public static class OwnConventions
        {
            [ProducesResponseType(typeof(Receipt), 202)]
            [ProducesResponseType(409)]
            [ApiConventionNameMatch(ApiConventionNameMatchBehavior.Prefix)]
            public static void Submit(
                [ApiConventionNameMatch(ApiConventionNameMatchBehavior.Any)]
                [ApiConventionTypeMatch(ApiConventionTypeMatchBehavior.Any)]
                object model) { }

            // Exact name, exact parameter name, a parameter type the action's must be assignable to.
            [ProducesResponseType(200)]
            [ProducesResponseType(404)]
            public static void Lookup(int id) { }

            [ProducesResponseType(200)]
            [ProducesResponseType(410)]
            public static void Archive(object id) { }

            // Variance: a list of strings is an IEnumerable<object>, a list of ints is not.
            [ProducesResponseType(200)]
            [ProducesResponseType(409)]
            public static void Replace(IEnumerable<object> items) { }

            // A params array takes any parameters from its position on.
            [ProducesResponseType(201)]
            public static void Bulk(params object[] items) { }

            [ProducesResponseType(200)]
            [ProducesResponseType(418)]
            [ApiConventionNameMatch(ApiConventionNameMatchBehavior.Suffix)]
            public static void Status() { }

            // A body typed by the convention, for a status ApiExplorer would type from the return type.
            [ProducesResponseType(typeof(Receipt), 201)]
            [ProducesResponseType(typeof(void), 200)]
            public static void Stamp(int id) { }

            // An int goes into the convention's int?.
            [ProducesResponseType(200)]
            [ProducesResponseType(406)]
            public static void Find(int? id) { }

            // A success status without a type that the action may answer without a body.
            [ProducesResponseType(202)]
            public static void KickOff(int id) { }
        }

        public static class FirstConventions
        {
            [ProducesResponseType(202)]
            [ProducesResponseType(404)]
            [ApiConventionNameMatch(ApiConventionNameMatchBehavior.Prefix)]
            public static void Get(
                [ApiConventionNameMatch(ApiConventionNameMatchBehavior.Suffix)]
                [ApiConventionTypeMatch(ApiConventionTypeMatchBehavior.Any)]
                object id) { }
        }
        """;

    /// <summary>The main backend: no convention on the assembly.</summary>
    public const string Main = $$"""
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.AspNetCore.Mvc.ApiExplorer;

        namespace Backend;

        {{Types}}

        {{OwnConventions}}

        [ApiController, Route("api/d"), ApiConventionType(typeof(DefaultApiConventions))]
        public class DefaultController : ControllerBase
        {
            [HttpGet("{id}")] public ActionResult<Item> Get(int id) => new Item(id);
            // Prefix: what follows "Get" starts with a capital; suffix: "itemId" ends in "Id".
            [HttpGet("item/{itemId}")] public ActionResult<Item> GetItem(int itemId) => new Item(itemId);
            // No prefix match: "a" after "Get" is no capital.
            [HttpGet("away/{id}")] public ActionResult<Item> Getaway(int id) => new Item(id);
            // No parameter match: "name" does not end in "id".
            [HttpGet("find")] public ActionResult<Item> FindByName(string name) => new Item(1);
            [HttpGet("find/{id}")] public async Task<ActionResult<Item>> Find(int id) { await Task.Yield(); return new Item(id); }
            // No parameter at all, where Get has one.
            [HttpGet] public ActionResult<Item[]> Get() => new[] { new Item(1) };
            [HttpPost] public ActionResult<Item> Post(Item item) => CreatedAtAction(nameof(Get), new { id = item.Id }, item);
            [HttpPost("create")] public ActionResult<Item> CreateItem(Item item) => CreatedAtAction(nameof(Get), new { id = item.Id }, item);
            [HttpPost("async")] public async Task<ActionResult<Item>> PostItemAsync(Item item) { await Task.Yield(); return Created("/api/d/1", item); }
            [HttpPost("untyped")] public IActionResult CreateUntyped(Item item) => Created("/api/d/1", item);
            [HttpPut("{id}")] public IActionResult Put(int id, Item item) => NoContent();
            // An untyped result answers a status the convention does not declare (Put declares 204).
            [HttpPut("untyped/{id}")] public IActionResult PutUntyped(int id, Item item) => Ok(item);
            [HttpPut("update/{id}")] public ActionResult<Item> Update(int id, Item item) => NoContent();
            [HttpPut("edit/{id}")] public ActionResult<Item> Edit(int id, Item item) => Ok(item);
            // An untyped result answers a status the convention does not declare (Delete declares 200).
            [HttpDelete("{id}")] public IActionResult Delete(int id) => NoContent();
            [HttpDelete("all/{id}")] public void DeleteAll(int id) { }
            [HttpGet("search")] public ActionResult<Item> Search(string q) => new Item(1);
            // Own response metadata switches the convention off.
            [HttpGet("own/{id}"), ProducesResponseType(typeof(Item), 200)] public ActionResult<Item> GetOwn(int id) => new Item(id);
            [HttpGet("default/{id}"), ProducesDefaultResponseType] public ActionResult<Item> GetDefault(int id) => new Item(id);
            // A [Produces] without a type does not.
            [HttpGet("json/{id}"), Produces("application/json")] public ActionResult<Item> GetJson(int id) => new Item(id);
            // [ApiConventionMethod] names the method, whatever the action's name and parameters.
            [HttpPost("make/{id}"), ApiConventionMethod(typeof(DefaultApiConventions), nameof(DefaultApiConventions.Post))]
            public ActionResult<Item> Make(int id) => Created("/api/d/1", new Item(id));
            [HttpGet("named/{id}"), ApiConventionMethod(typeof(OwnConventions), nameof(OwnConventions.Lookup))]
            public ActionResult<Item> Named(string id) => new Item(1);
        }

        // No [ApiController]: the framework applies no convention. ApiExplorer lists such a
        // controller only where it is asked to.
        [Route("api/plain"), ApiConventionType(typeof(DefaultApiConventions)), ApiExplorerSettings(IgnoreApi = false)]
        public class PlainController : ControllerBase
        {
            [HttpGet("{id}")] public ActionResult<Item> Get(int id) => new Item(id);
        }

        [ApiController, Route("api/own"), ApiConventionType(typeof(OwnConventions)), ProducesErrorResponseType(typeof(ErrorInfo))]
        public class OwnController : ControllerBase
        {
            [HttpPost("submit")] public ActionResult<Receipt> SubmitOrder(Item item) => Accepted(new Receipt("1"));
            [HttpGet("{id}")] public ActionResult<Item> Lookup(int id) => new Item(id);
            // long is not assignable to the convention's int.
            [HttpGet("long/{id}")] public ActionResult<Item> Lookup(long id) => new Item(1);
            // int? is not assignable to int.
            [HttpGet("nullable/{id}")] public ActionResult<Item> Lookup(int? id) => new Item(1);
            [HttpPut("strings")] public ActionResult<Item> Replace(List<string> items) => new Item(1);
            [HttpPut("numbers")] public ActionResult<Item> Replace(List<int> items) => new Item(1);
            [HttpPut("array")] public ActionResult<Item> Replace(string[] items) => new Item(1);
            [HttpDelete("{id}")] public ActionResult<Item> Archive(Guid id) => new Item(1);
            [HttpPost("bulk")] public IActionResult Bulk(Item[] items, bool dry) => Created("/api/own", items);
            [HttpGet("status")] public ActionResult<Item> GetStatus() => new Item(1);
            [HttpGet("find/{id}")] public ActionResult<Item> Find(int id) => new Item(id);
            [HttpPost("stamp/{id}")] public ActionResult<Item> Stamp(int id) => Created("/api/own", new Receipt("2"));
            // The convention's 202 without a type: Accepted() answers it without a body.
            [HttpPost("kickoff/{id}")] public ActionResult<Item> KickOff(int id) => id == 0 ? Accepted() : Accepted(new Item(id));
        }

        // Several convention types: the first that has a matching method wins.
        [ApiController, Route("api/first"), ApiConventionType(typeof(FirstConventions)), ApiConventionType(typeof(DefaultApiConventions))]
        public class FirstController : ControllerBase
        {
            [HttpGet("{id}")] public ActionResult<Item> Get(int id) => new Item(id);
            [HttpPost] public ActionResult<Item> Post(Item item) => Created("/api/first", item);
        }

        [ApiController, Route("api/second"), ApiConventionType(typeof(DefaultApiConventions)), ApiConventionType(typeof(FirstConventions))]
        public class SecondController : ControllerBase
        {
            [HttpGet("{id}")] public ActionResult<Item> Get(int id) => new Item(id);
        }

        // Annotations without a type and without a convention: the same body rules.
        [ApiController, Route("api/annotated")]
        public class AnnotatedController : ControllerBase
        {
            [HttpPost("kickoff/{id}"), ProducesResponseType(200), ProducesResponseType(202)]
            public ActionResult<Item> KickOff(int id) => id == 0 ? Accepted() : Accepted(new Item(id));
            [HttpPut("save/{id}"), ProducesResponseType(200), ProducesResponseType(204)]
            public ActionResult<Item> Save(int id) => NoContent();
        }

        // Response metadata on the controller switches the convention off for every action.
        [ApiController, Route("api/meta"), ApiConventionType(typeof(DefaultApiConventions)), ProducesResponseType(409)]
        public class MetaController : ControllerBase
        {
            [HttpGet("{id}")] public ActionResult<Item> Get(int id) => new Item(id);
        }

        [ApiConventionType(typeof(OwnConventions))]
        public abstract class ConventionBase : ControllerBase
        {
        }

        // A convention of the base class, next to one of its own.
        [ApiController, Route("api/derived"), ApiConventionType(typeof(DefaultApiConventions))]
        public class DerivedController : ConventionBase
        {
            [HttpGet("{id}")] public ActionResult<Item> Get(int id) => new Item(id);
            [HttpGet("lookup/{id}")] public ActionResult<Item> Lookup(int id) => new Item(id);
        }

        // Only the convention of the base class.
        [ApiController, Route("api/inherits")]
        public class InheritsController : ConventionBase
        {
            [HttpGet("{id}")] public ActionResult<Item> Get(int id) => new Item(id);
            [HttpGet("lookup/{id}")] public ActionResult<Item> Lookup(int id) => new Item(id);
        }
        """;

    /// <summary>A convention on the assembly, and a controller with one of its own.</summary>
    public const string OnAssembly = $$"""
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.AspNetCore.Mvc.ApiExplorer;

        [assembly: ApiConventionType(typeof(DefaultApiConventions))]

        namespace Backend;

        {{Types}}

        {{OwnConventions}}

        [ApiController, Route("api/a")]
        public class AssemblyController : ControllerBase
        {
            [HttpGet("{id}")] public ActionResult<Item> Get(int id) => new Item(id);
            [HttpPost] public ActionResult<Item> Post(Item item) => Created("/api/a", item);
        }

        // A convention of the controller's own: the assembly's is not looked at.
        [ApiController, Route("api/b"), ApiConventionType(typeof(OwnConventions))]
        public class OwnController : ControllerBase
        {
            [HttpGet("{id}")] public ActionResult<Item> Get(int id) => new Item(id);
            [HttpGet("lookup/{id}")] public ActionResult<Item> Lookup(int id) => new Item(id);
        }
        """;

    /// <summary>A response type among MVC's global filters: response metadata of every action.</summary>
    public const string GlobalFilter = $$"""
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.Extensions.DependencyInjection;

        namespace Backend;

        {{Types}}

        public static class Startup
        {
            public static void Configure(IServiceCollection services)
                => services.AddControllers(options => options.Filters.Add(new ProducesResponseTypeAttribute(typeof(ErrorInfo), 500)));
        }

        [ApiController, Route("api/g"), ApiConventionType(typeof(DefaultApiConventions))]
        public class GlobalController : ControllerBase
        {
            [HttpPost] public ActionResult<Item> Post(Item item) => Created("/api/g", item);
        }
        """;

    /// <summary>The convention type of <see cref="WithLibrary"/>, in a referenced assembly.</summary>
    public const string Library = """
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.AspNetCore.Mvc.ApiExplorer;

        namespace Library;

        public record Problem(string Reason);

        public static class LibraryConventions
        {
            [ProducesResponseType(201)]
            [ProducesResponseType(typeof(Problem), 422)]
            [ApiConventionNameMatch(ApiConventionNameMatchBehavior.Prefix)]
            public static void Register(
                [ApiConventionNameMatch(ApiConventionNameMatchBehavior.Any)]
                [ApiConventionTypeMatch(ApiConventionTypeMatchBehavior.Any)]
                object model) { }
        }
        """;

    /// <summary>A backend that uses the convention type of <see cref="Library"/>.</summary>
    public const string WithLibrary = $$"""
        using Microsoft.AspNetCore.Mvc;
        using Library;

        namespace Backend;

        {{Types}}

        [ApiController, Route("api/l"), ApiConventionType(typeof(LibraryConventions))]
        public class LibraryController : ControllerBase
        {
            [HttpPost] public ActionResult<Item> RegisterItem(Item item) => Created("/api/l", item);
        }
        """;
}
