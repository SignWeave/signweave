using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #47: what a controller inherits. MVC routes the actions a base controller declares under
/// every controller derived from it, and takes the <c>[Route]</c> of the nearest class that has
/// one. What the framework does with each case is pinned by
/// <c>ControllerInheritanceRoundTripTests</c> in the .NET generator's tests.
/// </summary>
public sealed class ControllerInheritanceTests
{
    private static IReadOnlyList<RestResource> Extract(string source)
    {
        var compilation = CompilationFixture.Build("using Microsoft.AspNetCore.Mvc;\nnamespace Test;\n" + source);
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));

        return SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Test",
            Target = "typescript",
        }).Model.Rest;
    }

    /// <summary><c>VERB prefix|path</c> of every operation, by name.</summary>
    private static string[] Describe(RestResource resource)
        => resource.Operations.Select(o => $"{o.Name}: {o.Method.ToString().ToUpperInvariant()} {resource.RoutePrefix}|{o.Path}").ToArray();

    [Fact]
    public void A_Derived_Controller_Has_The_Actions_And_The_Route_Of_Its_Base()
    {
        var resource = Assert.Single(Extract("""
            [ApiController, Route("api/base")]
            public abstract class BaseController : ControllerBase
            {
                [HttpGet("ping")] public string Ping() => "";
            }
            public class PlainController : BaseController
            {
                [HttpGet("own")] public string Own() => "";
            }
            """));

        Assert.Equal("Plain", resource.Name);
        Assert.Equal(["Own: GET api/base|own", "Ping: GET api/base|ping"], Describe(resource));
    }

    [Fact]
    public void The_Route_Of_The_Nearest_Class_That_Has_One_Replaces_The_Others()
    {
        var resources = Extract("""
            [ApiController, Route("api/base")]
            public abstract class BaseController : ControllerBase
            {
                [HttpGet("ping")] public string Ping() => "";
            }
            [Route("api/own")] public class OwnController : BaseController { }
            [Route("api/mid")] public abstract class MidController : BaseController { }
            public class LeafController : MidController { }
            """);

        Assert.Equal(["Leaf", "Own"], resources.Select(r => r.Name));
        Assert.Equal(["Ping: GET api/mid|ping"], Describe(resources[0]));
        Assert.Equal(["Ping: GET api/own|ping"], Describe(resources[1]));
    }

    [Fact]
    public void Of_Several_Routes_On_One_Class_The_First_Is_The_Clients()
    {
        // MVC serves the actions under both; a client needs one.
        var resource = Assert.Single(Extract("""
            [ApiController, Route("api/two"), Route("api/deux")]
            public class TwoController : ControllerBase
            {
                [HttpGet("ping")] public string Ping() => "";
            }
            """));

        Assert.Equal(["Ping: GET api/two|ping"], Describe(resource));
    }

    [Fact]
    public void An_Override_Keeps_The_Route_Of_The_Method_It_Overrides_Unless_It_Has_Its_Own()
    {
        var resource = Assert.Single(Extract("""
            [ApiController, Route("api/base")]
            public abstract class BaseController : ControllerBase
            {
                [HttpGet("virt")] public virtual string Virt() => "";
                [HttpGet("re")] public virtual string Re() => "";
                [HttpGet("abs")] public abstract string Abs();
            }
            public class PlainController : BaseController
            {
                public override string Virt() => "";
                [HttpPost("re2")] public override string Re() => "";
                public override string Abs() => "";
            }
            """));

        // Each action once: the override stands for the method it overrides.
        Assert.Equal(["Abs: GET api/base|abs", "Re: POST api/base|re2", "Virt: GET api/base|virt"], Describe(resource));
    }

    [Fact]
    public void An_Override_Without_A_Route_Has_The_Route_Of_The_First_Declaration()
    {
        // MVC looks at the override and then at the method that declared the action first,
        // not at the overrides in between.
        var resource = Assert.Single(Extract("""
            [ApiController, Route("api")]
            public abstract class BaseController : ControllerBase
            {
                [HttpGet("first")] public virtual string Get() => "";
            }
            public abstract class MidController : BaseController
            {
                [HttpGet("mid")] public override string Get() => "";
            }
            public class LeafController : MidController
            {
                public override string Get() => "";
            }
            """));

        Assert.Equal(["Get: GET api|first"], Describe(resource));
    }

    [Fact]
    public void What_Is_No_Action_In_The_Base_Is_None_In_The_Derived_Controller()
    {
        var resource = Assert.Single(Extract("""
            [ApiController, Route("api/base")]
            public abstract class BaseController : ControllerBase
            {
                [HttpGet("ping")] public string Ping() => "";
                [HttpGet("helper"), NonAction] public string Helper() => "";
                [HttpGet("non"), NonAction] public virtual string Non() => "";
                [HttpGet("gen")] public string Gen<T>() => "";
                [HttpGet("stat")] public static string Stat() => "";
                [HttpGet("prot")] protected string Prot() => "";
            }
            public class PlainController : BaseController
            {
                // [NonAction] is inherited by the override.
                [HttpGet("non")] public override string Non() => "";
                [HttpGet("gen2")] public string Gen2<T>() => "";
            }
            """));

        Assert.Equal(["Ping: GET api/base|ping"], Describe(resource));
    }

    [Fact]
    public void A_Method_That_Hides_An_Action_Leaves_It_An_Action()
    {
        var resource = Assert.Single(Extract("""
            [ApiController, Route("api/base")]
            public abstract class BaseController : ControllerBase
            {
                [HttpGet("hide")] public string Hide() => "";
            }
            public class PlainController : BaseController
            {
                [HttpGet("hide2")] public new string Hide() => "";
            }
            """));

        Assert.Equal(["GET api/base|hide", "GET api/base|hide2"], resource.Operations.Select(o => $"{o.Method.ToString().ToUpperInvariant()} {resource.RoutePrefix}|{o.Path}").Order());
    }

    [Fact]
    public void A_Generic_Base_Controller_Gives_Its_Actions_The_Type_Argument()
    {
        var resources = Extract("""
            public record Item(int Id);
            public class CrudController<T> : ControllerBase
            {
                [HttpGet("{id}")] public T Get(int id) => default!;
                [HttpPost] public void Create(T item) { }
            }
            [ApiController, Route("api/items")]
            public class ItemsController : CrudController<Item> { }
            """);

        // The generic class is no controller itself: MVC cannot create it.
        var resource = Assert.Single(resources);
        Assert.Equal("Items", resource.Name);
        Assert.Equal(["Create: POST api/items|", "Get: GET api/items|{id}"], Describe(resource));

        var item = new TypeId("Test.Item");
        Assert.Equal(item, Assert.IsType<NamedTypeRef>(resource.Operations[0].Body!.Type).Target);
        Assert.Equal(item, Assert.IsType<NamedTypeRef>(Assert.Single(resource.Operations[1].Responses, r => r.StatusCode == 200).Type).Target);
    }

    [Fact]
    public void ApiController_On_A_Base_Class_Applies_To_Inherited_Actions()
    {
        // The inherited action's parameter is read from the body, which only [ApiController] infers.
        var resource = Assert.Single(Extract("""
            public record Item(int Id);
            [ApiController, Route("api/base")]
            public abstract class BaseController : ControllerBase
            {
                [HttpPost("{id}")] public void Save(int id, Item item) { }
            }
            public class PlainController : BaseController { }
            """));

        var save = Assert.Single(resource.Operations);
        Assert.Equal(RestParameterLocation.Path, Assert.Single(save.Parameters).Location);
        Assert.NotNull(save.Body);
    }

    private const string Overrides = """
        public class Filter { public int Page { get; set; } }
        public record Item(int Id);
        [ApiController, Route("api")]
        public abstract class BaseController : ControllerBase
        {
            [HttpPost("q")] public virtual int Query([FromQuery] Filter filter) => 1;
            [HttpPost("named/{id}")] public virtual int Named([FromRoute(Name = "id")] int key, [FromQuery(Name = "p")] int page) => 1;
            [HttpPost("form")] public virtual int Form([FromForm] string title) => 1;
            [HttpGet("secret"), Microsoft.AspNetCore.Authorization.Authorize] public virtual int Secret() => 1;
            [HttpGet("open"), Microsoft.AspNetCore.Authorization.AllowAnonymous] public virtual int Open() => 1;
            [HttpGet("doc"), ProducesResponseType(typeof(Item), 404)] public virtual ActionResult<int> Doc() => 1;
            [HttpGet("old"), System.Obsolete("gone")] public virtual int Old() => 1;
        }
        [Microsoft.AspNetCore.Authorization.Authorize]
        public class PlainController : BaseController
        {
            public override int Query(Filter filter) => 2;
            public override int Named(int key, int page) => 2;
            public override int Form(string title) => 2;
            public override int Secret() => 2;
            public override int Open() => 2;
            public override ActionResult<int> Doc() => 2;
            public override int Old() => 2;
        }
        """;

    [Fact]
    public void An_Override_Has_The_Parameter_Attributes_Of_The_Action_It_Overrides()
    {
        var operations = Assert.Single(Extract(Overrides)).Operations.ToDictionary(o => o.Name);

        // [FromQuery] on the base makes the object a query object, not the body.
        var filter = Assert.Single(operations["Query"].Parameters);
        Assert.Equal(RestParameterLocation.Query, filter.Location);
        Assert.NotNull(filter.QueryMembers);
        Assert.Null(operations["Query"].Body);

        // The names the base gives are the names the values are sent under.
        Assert.Equal(
            ["Path:key[id]", "Query:page[p]"],
            operations["Named"].Parameters.Select(p => $"{p.Location}:{p.Name}[{p.BinderName}]"));

        Assert.Equal(["title"], operations["Form"].Form!.Fields.Select(f => f.Name));
    }

    [Fact]
    public void An_Override_Has_The_Response_Annotations_And_The_Authorization_Of_The_Action_It_Overrides()
    {
        var operations = Assert.Single(Extract(Overrides)).Operations.ToDictionary(o => o.Name, o => string.Join(",", o.Responses.Select(r => r.StatusCode)));

        // [Authorize] on the controller: 401 for every action …
        Assert.Equal("200,401", operations["Secret"]);
        // … but the one whose base says [AllowAnonymous].
        Assert.Equal("200", operations["Open"]);
        // [ProducesResponseType] of the base.
        Assert.Equal("200,401,404", operations["Doc"]);
    }

    [Fact]
    public void An_Attribute_That_Is_Not_Inherited_Stays_With_The_Action_That_Declares_It()
        // [Obsolete] is declared with Inherited = false, and the framework's reflection agrees.
        => Assert.Null(Assert.Single(Extract(Overrides)).Operations.Single(o => o.Name == "Old").Obsolete);
}
