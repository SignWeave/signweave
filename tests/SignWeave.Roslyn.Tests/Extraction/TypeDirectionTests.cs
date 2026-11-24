using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #199, ADR 0033: the directions a type is used in. A type is sent when a request body, a query
/// object, a form member, a path or query parameter or a parameter of an invoked hub method
/// reaches it; received when a response body, a hub method's result or a receiver event's
/// parameter does. A type inherits the directions of every type that references it.
/// </summary>
public sealed class TypeDirectionTests
{
    private const TypeDirections Both = TypeDirections.Sent | TypeDirections.Received;

    private const string Usings = """
        using System.Collections.Generic;
        using System.Text.Json.Serialization;
        using System.Threading.Tasks;
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.AspNetCore.SignalR;
        using SignWeave;

        """;

    [Fact]
    public void A_Request_Body_Is_Sent_And_A_Response_Body_Is_Received()
    {
        var directions = Directions("""
            namespace Test
            {
                public record Draft(string Text);
                public record Item(int Id);
                public record Note(string Text);

                [ApiController, Route("items")]
                public class ItemsController : ControllerBase
                {
                    [HttpPost] public ActionResult<Item> Create(Draft draft) => throw null!;
                    [HttpPut] public ActionResult<Note> Replace(Note note) => throw null!;
                }
            }
            """);

        Assert.Equal(TypeDirections.Sent, directions["Test.Draft"]);
        Assert.Equal(TypeDirections.Received, directions["Test.Item"]);
        Assert.Equal(Both, directions["Test.Note"]);
    }

    [Fact]
    public void A_Nested_Type_Inherits_The_Directions_Of_Every_Type_That_References_It()
    {
        var directions = Directions("""
            namespace Test
            {
                public record Draft(Address ShipTo, List<Line> Lines, Dictionary<string, Tag> Tags);
                public record Item(int Id, Address BillTo, Stamp[] Stamps);
                public record Address(string City, Country Country);
                public record Line(string Sku);
                public record Tag(string Text);
                public record Stamp(string At);
                public enum Country { One, Two }

                [ApiController, Route("items")]
                public class ItemsController : ControllerBase
                {
                    [HttpPost] public ActionResult<Item> Create(Draft draft) => throw null!;
                }
            }
            """);

        Assert.Equal(Both, directions["Test.Address"]);
        Assert.Equal(Both, directions["Test.Country"]);
        Assert.Equal(TypeDirections.Sent, directions["Test.Line"]);
        Assert.Equal(TypeDirections.Sent, directions["Test.Tag"]);
        Assert.Equal(TypeDirections.Received, directions["Test.Stamp"]);
    }

    [Fact]
    public void A_Type_Only_A_Property_The_Server_Never_Reads_References_Is_Not_Sent()
    {
        var directions = Directions("""
            namespace Test
            {
                public class Draft
                {
                    public string Text { get; set; } = "";
                    public Summary Summary => throw null!;
                }
                public record Summary(int Words);

                [ApiController, Route("items")]
                public class ItemsController : ControllerBase
                {
                    [HttpPost] public ActionResult<Draft> Create(Draft draft) => throw null!;
                }
            }
            """);

        Assert.Equal(Both, directions["Test.Draft"]);
        Assert.Equal(TypeDirections.Received, directions["Test.Summary"]);
    }

    [Fact]
    public void A_Generic_Type_And_Its_Type_Arguments_Take_The_Direction_Of_The_Reference()
    {
        var directions = Directions("""
            namespace Test
            {
                public record Page<T>(IReadOnlyList<T> Items, int Total);
                public record Batch<T>(IReadOnlyList<T> Items);
                public record Item(int Id);
                public record Draft(string Text);

                [ApiController, Route("items")]
                public class ItemsController : ControllerBase
                {
                    [HttpGet] public ActionResult<Page<Item>> List() => throw null!;
                    [HttpPost] public IActionResult Import(Batch<Draft> drafts) => throw null!;
                }
            }
            """);

        Assert.Equal(TypeDirections.Received, directions["Test.Page<T>"]);
        Assert.Equal(TypeDirections.Received, directions["Test.Item"]);
        Assert.Equal(TypeDirections.Sent, directions["Test.Batch<T>"]);
        Assert.Equal(TypeDirections.Sent, directions["Test.Draft"]);
    }

    [Fact]
    public void The_Variants_Of_A_Polymorphic_Base_Take_Its_Directions()
    {
        var directions = Directions(Shapes + """
            namespace Test
            {
                [ApiController, Route("shapes")]
                public class ShapesController : ControllerBase
                {
                    [HttpGet] public ActionResult<Shape> Get() => throw null!;
                    [HttpPost] public IActionResult Add(Shape shape) => throw null!;
                }
            }
            """);

        Assert.Equal(Both, directions["Test.Shape"]);
        Assert.Equal(Both, directions["Test.Shape:union"]);
        Assert.Equal(Both, directions["Test.Circle"]);
        Assert.Equal(Both, directions["Test.Square"]);
        Assert.Equal(Both, directions["Test.Point"]);
    }

    [Fact]
    public void A_Variant_That_Is_Referenced_Itself_Does_Not_Give_Its_Direction_To_The_Other_Variants()
    {
        var directions = Directions(Shapes + """
            namespace Test
            {
                [ApiController, Route("shapes")]
                public class ShapesController : ControllerBase
                {
                    [HttpGet] public ActionResult<Shape> Get() => throw null!;
                    [HttpPost] public IActionResult AddCircle(Circle circle) => throw null!;
                }
            }
            """);

        Assert.Equal(Both, directions["Test.Circle"]);
        // The base's own fields are fields of the circle that is sent, so what they reference is
        // sent; the base itself is named only where the union is received.
        Assert.Equal(TypeDirections.Received, directions["Test.Shape"]);
        Assert.Equal(Both, directions["Test.Point"]);
        Assert.Equal(TypeDirections.Received, directions["Test.Shape:union"]);
        Assert.Equal(TypeDirections.Received, directions["Test.Square"]);
    }

    [Fact]
    public void A_Plain_Base_Has_No_Direction_Of_Its_Own_And_Its_Fields_Take_Those_Of_The_Derived_Records()
    {
        var directions = Directions("""
            namespace Test
            {
                public class Entity { public Stamp Created { get; set; } = null!; }
                public class Item : Entity { public int Id { get; set; } }
                public class Draft : Entity { public string Text { get; set; } = ""; }
                public record Stamp(string At);

                [ApiController, Route("items")]
                public class ItemsController : ControllerBase
                {
                    [HttpPost] public ActionResult<Item> Create(Draft draft) => throw null!;
                }
            }
            """);

        Assert.Equal(TypeDirections.Received, directions["Test.Item"]);
        Assert.Equal(TypeDirections.Sent, directions["Test.Draft"]);
        // No position names the base; it is in the model for the records derived from it.
        Assert.Equal(TypeDirections.None, directions["Test.Entity"]);
        Assert.Equal(Both, directions["Test.Stamp"]);
    }

    [Fact]
    public void A_Base_That_Is_Named_Itself_Has_The_Directions_Of_Those_Positions_Only()
    {
        var directions = Directions("""
            namespace Test
            {
                public class Entity { public int Id { get; set; } }
                public class Draft : Entity { public string Text { get; set; } = ""; }

                [ApiController, Route("items")]
                public class ItemsController : ControllerBase
                {
                    [HttpPost] public ActionResult<Entity> Create(Draft draft) => throw null!;
                }
            }
            """);

        Assert.Equal(TypeDirections.Received, directions["Test.Entity"]);
        Assert.Equal(TypeDirections.Sent, directions["Test.Draft"]);
    }

    [Fact]
    public void A_Type_Only_A_Field_That_Does_Not_Cross_The_Wire_References_Is_Removed_With_The_Field()
    {
        // The draft is only sent, and the server never reads its summary: no shape has the
        // field, so nothing emitted references the summary's type or what that references.
        var result = Extract("""
            namespace Test
            {
                public class Draft
                {
                    public string Text { get; set; } = "";
                    public Summary Summary => throw null!;
                }
                public record Summary(int Words, Detail Detail);
                public record Detail(string Note);
                public record Item(int Id);

                [ApiController, Route("items")]
                public class ItemsController : ControllerBase
                {
                    [HttpPost] public ActionResult<Item> Create(Draft draft) => throw null!;
                }
            }
            """);

        Assert.Equal(["Test.Draft", "Test.Item"], result.Model.Types.Select(t => t.Id.Value));
        Assert.Equal(["Text"], result.Model.Types.OfType<RecordType>().Single(t => t.Name == "Draft").Fields.Select(f => f.Name));
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SW4002");
    }

    [Fact]
    public void A_Variant_Nothing_Names_Is_Removed_When_Only_Another_Variant_Is_Used()
    {
        var result = Extract(Shapes + """
            namespace Test
            {
                [ApiController, Route("shapes")]
                public class ShapesController : ControllerBase
                {
                    [HttpPost] public IActionResult AddCircle(Circle circle) => throw null!;
                }
            }
            """);

        // The base stays for the circle that derives from it; the union and the square go.
        Assert.Equal(["Test.Circle", "Test.Point", "Test.Shape"], result.Model.Types.Select(t => t.Id.Value));
    }

    [Fact]
    public void A_Query_Object_Its_Members_And_A_Plain_Parameter_Are_Sent()
    {
        var directions = Directions("""
            namespace Test
            {
                public class Filter
                {
                    public string? Text { get; set; }
                    public Sort Sort { get; set; } = new();
                    public Order Order { get; set; }
                }
                public class Sort { public string? Field { get; set; } }
                public enum Order { Up, Down }
                public enum Mode { Fast, Slow }
                public enum Kind { One, Two }
                public record Item(int Id);

                [ApiController, Route("items")]
                public class ItemsController : ControllerBase
                {
                    [HttpGet("{kind}")] public ActionResult<Item> List(Kind kind, [FromQuery] Filter filter, [FromQuery] Mode mode) => throw null!;
                }
            }
            """);

        Assert.Equal(TypeDirections.Sent, directions["Test.Filter"]);
        Assert.Equal(TypeDirections.Sent, directions["Test.Sort"]);
        Assert.Equal(TypeDirections.Sent, directions["Test.Order"]);
        Assert.Equal(TypeDirections.Sent, directions["Test.Mode"]);
        Assert.Equal(TypeDirections.Sent, directions["Test.Kind"]);
        Assert.Equal(TypeDirections.Received, directions["Test.Item"]);
    }

    [Fact]
    public void The_Type_Of_A_Form_Member_Is_Sent()
    {
        var directions = Directions("""
            namespace Test
            {
                public enum Visibility { Open, Hidden }
                public class Upload
                {
                    public IFormFile File { get; set; } = null!;
                    public Visibility Visibility { get; set; }
                }
                public record Stored(string Name, Visibility Visibility);

                [ApiController, Route("files")]
                public class FilesController : ControllerBase
                {
                    [HttpPost] public IActionResult Add([FromForm] Upload upload) => throw null!;
                    [HttpPost("more")] public ActionResult<Stored> More([FromForm] Upload upload) => throw null!;
                }
            }
            """);

        Assert.Equal(TypeDirections.Sent | TypeDirections.Received, directions["Test.Visibility"]);
        Assert.Equal(TypeDirections.Received, directions["Test.Stored"]);
    }

    [Fact]
    public void A_Hub_Method_Sends_Its_Parameters_And_Receives_Its_Result_And_A_Receiver_Event_Receives()
    {
        var directions = Directions("""
            namespace Test
            {
                public record Message(string Text);
                public record Receipt(int Id);
                public record Notice(string Text);
                public record Presence(string User);

                public interface IChatClient
                {
                    Task Notified(Notice notice);
                    Task Seen(Presence presence);
                }

                public class ChatHub : Hub<IChatClient>
                {
                    public Task<Receipt> Send(Message message) => throw null!;
                    public Task Announce(Presence presence) => throw null!;
                }
            }
            """);

        Assert.Equal(TypeDirections.Sent, directions["Test.Message"]);
        Assert.Equal(TypeDirections.Received, directions["Test.Receipt"]);
        Assert.Equal(TypeDirections.Received, directions["Test.Notice"]);
        Assert.Equal(Both, directions["Test.Presence"]);
    }

    [Fact]
    public void Every_Response_Arm_Is_Received_Also_An_Annotated_A_Well_Known_And_A_Global_One()
    {
        var directions = Directions(
            """
            namespace Test
            {
                public record Item(int Id);
                public record Conflict(string Reason);
                public record Failure(string Code);

                [ApiController, Route("items")]
                public class ItemsController : ControllerBase
                {
                    [HttpGet]
                    [ProducesResponseType(typeof(Conflict), 409)]
                    [ProducesResponseType(typeof(ProblemDetails), 404)]
                    public ActionResult<Item> Get() => throw null!;
                }
            }
            """,
            config: """
                responses:
                  global:
                    - type: Test.Failure
                      statuses: [500]
                """);

        Assert.Equal(TypeDirections.Received, directions["Test.Item"]);
        Assert.Equal(TypeDirections.Received, directions["Test.Conflict"]);
        Assert.Equal(TypeDirections.Received, directions["Microsoft.AspNetCore.Mvc.ProblemDetails"]);
        Assert.Equal(TypeDirections.Received, directions["Test.Failure"]);
    }

    [Fact]
    public void An_Operation_The_Target_Leaves_Out_Gives_No_Direction()
    {
        var directions = Directions("""
            namespace Test
            {
                public record Item(int Id);

                [ApiController, Route("items")]
                public class ItemsController : ControllerBase
                {
                    [HttpGet] public ActionResult<Item> Get() => throw null!;

                    [HttpPost, ClientExclude]
                    public IActionResult Internal(Item item) => throw null!;
                }
            }
            """);

        Assert.Equal(TypeDirections.Received, directions["Test.Item"]);
    }

    [Fact]
    public void A_Type_That_Is_Only_Included_Explicitly_Is_Taken_As_Used_In_Both_Directions()
    {
        var directions = Directions("""
            namespace Test
            {
                [ClientInclude] public record Retained(Part Part);
                public record Part(int Id);
                public record Item(int Id);

                [ApiController, Route("items")]
                public class ItemsController : ControllerBase
                {
                    [HttpGet] public ActionResult<Item> Get() => throw null!;
                    [HttpPost, ClientExclude] public IActionResult Internal(Retained retained) => throw null!;
                }
            }
            """);

        Assert.Equal(Both, directions["Test.Retained"]);
        Assert.Equal(Both, directions["Test.Part"]);
    }

    [Fact]
    public void An_Included_Type_That_Is_Referenced_Has_The_Directions_Of_Its_References_Only()
    {
        var directions = Directions("""
            namespace Test
            {
                [ClientInclude] public record Item(int Id);

                [ApiController, Route("items")]
                public class ItemsController : ControllerBase
                {
                    [HttpGet] public ActionResult<Item> Get() => throw null!;
                }
            }
            """);

        Assert.Equal(TypeDirections.Received, directions["Test.Item"]);
    }

    private const string Shapes = """
        namespace Test
        {
            [JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
            [JsonDerivedType(typeof(Circle), "circle")]
            [JsonDerivedType(typeof(Square), "square")]
            public abstract record Shape(Point Origin);
            public sealed record Circle(Point Origin, double Radius) : Shape(Origin);
            public sealed record Square(Point Origin, double Side) : Shape(Origin);
            public sealed record Point(int X, int Y);
        }

        """;

    private static Dictionary<string, TypeDirections> Directions(string source, string? config = null)
        => Extract(source, config).Model.Types.ToDictionary(t => t.Id.Value, t => t.Directions);

    private static ExtractionResult Extract(string source, string? config = null)
    {
        var compilation = CompilationFixture.Build(Usings + source);
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));
        return SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Test",
            Target = "typescript",
            Config = SignWeave.Tests.Shared.TestConfig.WithoutValidationArm(config is null ? null : SignWeave.Config.ConfigLoader.Parse(config)),
        });
    }
}
