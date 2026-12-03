using SignWeave.Config;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #176: a type is emitted when something that is emitted for the target references it, or when
/// it is included explicitly. A type only an excluded controller, an excluded action, an excluded
/// hub method or a left-out streaming hub method uses is not emitted, and takes no part in the
/// name-collision check.
/// </summary>
public sealed class UnreferencedTypeTests
{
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
    public void A_Type_Only_An_Excluded_Hub_Method_Uses_Is_Not_Emitted_And_Cannot_Collide()
    {
        // The example of the issue: no generated signature names B.Item.
        var result = Extract("""
            namespace A { public record Item(int Id); }
            namespace B { public record Item(string Code); }

            namespace Test
            {
                public class FeedHub : Hub
                {
                    public Task<A.Item> Get() => throw null!;

                    [ClientExclude]
                    public Task<B.Item> Internal() => throw null!;
                }
            }
            """);

        Assert.Equal(["A.Item"], TypeIds(result));
    }

    [Fact]
    public void A_Type_Only_An_Excluded_Action_Uses_Is_Not_Emitted_And_Cannot_Collide()
    {
        var result = Extract("""
            namespace A { public record Item(int Id); }
            namespace B { public record Item(string Code); public record Draft(string Text); }

            namespace Test
            {
                [ApiController, Route("items")]
                public class ItemsController : ControllerBase
                {
                    [HttpGet] public ActionResult<A.Item> Get() => throw null!;

                    [HttpPost, ClientExclude]
                    public ActionResult<B.Item> Internal(B.Draft draft) => throw null!;
                }
            }
            """);

        Assert.Equal(["A.Item"], TypeIds(result));
    }

    [Fact]
    public void The_Types_Of_A_Controller_Excluded_In_The_Config_Are_Not_Emitted_And_Cannot_Collide()
    {
        const string source = """
            namespace A { public record Item(int Id); }
            namespace B { public record Item(string Code); }

            namespace Test
            {
                [ApiController, Route("items")]
                public class ItemsController : ControllerBase
                {
                    [HttpGet] public ActionResult<A.Item> Get() => throw null!;
                }

                [ApiController, Route("legacy")]
                public class LegacyController : ControllerBase
                {
                    [HttpGet] public ActionResult<B.Item> Get() => throw null!;
                }
            }
            """;

        var result = Extract(source, config: """
            targets:
              - name: typescript
                exclude: ["Test.LegacyController"]
            """);

        Assert.Equal(["Items"], result.Model.Rest.Select(r => r.Name));
        Assert.Equal(["A.Item"], TypeIds(result));
        // With both controllers emitted the collision is real, and still reported.
        var ex = Assert.Throws<ExtractionException>(() => Extract(source));
        Assert.Contains("'A.Item' and 'B.Item' would both be emitted as 'Item'", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_Type_Shared_By_An_Included_And_An_Excluded_Method_Stays()
    {
        var result = Extract("""
            namespace Test
            {
                public record Shared(int Id);
                public record Hidden(int Id);

                public class FeedHub : Hub
                {
                    public Task<Shared> Get() => throw null!;
                    [ClientExclude] public Task<Shared> Internal(Hidden hidden) => throw null!;
                }

                [ApiController, Route("items")]
                public class ItemsController : ControllerBase
                {
                    [HttpGet, ClientExclude] public ActionResult<Shared> Get() => throw null!;
                }
            }
            """);

        Assert.Equal(["Test.Shared"], TypeIds(result));
    }

    [Fact]
    public void A_Type_Goes_With_The_Type_That_Alone_References_It_And_Stays_With_One_That_Is_Kept()
    {
        var result = Extract("""
            namespace Test
            {
                public record Page<T>(IReadOnlyList<T> Items, PageInfo Info);
                public record PageInfo(int Total);
                public record Order(int Id, Address ShipTo, Dictionary<string, Tag[]> Tags);
                public record Address(string City);
                public record Tag(string Name);
                public enum Mode { On, Off }

                public record Secret(SecretPart Part, Address Origin, SecretKind Kind);
                public record SecretPart(SecretLeaf Leaf);
                public record SecretLeaf(int Value);
                public enum SecretKind { A, B }

                [ApiController, Route("orders")]
                public class OrdersController : ControllerBase
                {
                    [HttpGet] public ActionResult<Page<Order>> List(Mode mode) => throw null!;
                    [HttpGet("secret"), ClientExclude] public ActionResult<Page<Secret>> Secrets() => throw null!;
                }
            }
            """);

        Assert.Equal(
            ["Test.Address", "Test.Mode", "Test.Order", "Test.Page<T>", "Test.PageInfo", "Test.Tag"],
            TypeIds(result));
    }

    [Fact]
    public void The_Derived_Types_Of_A_Kept_Polymorphic_Base_Stay_And_Those_Of_A_Pruned_One_Go()
    {
        var result = Extract("""
            namespace Test
            {
                [JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
                [JsonDerivedType(typeof(Circle), "circle")]
                [JsonDerivedType(typeof(Square), "square")]
                public abstract record Shape(string Name);
                public sealed record Circle(string Name, double Radius, Unit Unit) : Shape(Name);
                public sealed record Square(string Name, double Side) : Shape(Name);
                public enum Unit { Mm, Cm }

                [JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
                [JsonDerivedType(typeof(Cat), "cat")]
                [JsonDerivedType(typeof(Dog), "dog")]
                public abstract record Animal(string Name);
                public sealed record Cat(string Name) : Animal(Name);
                public sealed record Dog(string Name) : Animal(Name);

                [JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
                [JsonDerivedType(typeof(Card), "card")]
                [JsonDerivedType(typeof(Cash), "cash")]
                public abstract record Payment(int Amount);
                public sealed record Card(int Amount, string Number) : Payment(Amount);
                public sealed record Cash(int Amount) : Payment(Amount);

                [ApiController, Route("things")]
                public class ThingsController : ControllerBase
                {
                    [HttpGet("shape")] public ActionResult<Shape> GetShape() => throw null!;
                    // Only one derived type is named: its base stays for it. Nothing names the union or
                    // the sibling, so they have no direction and go (ADR 0033).
                    [HttpGet("card")] public ActionResult<Card> GetCard() => throw null!;
                    [HttpGet("animal"), ClientExclude] public ActionResult<Animal> GetAnimal() => throw null!;
                }
            }
            """);

        Assert.Equal(
            [
                "Test.Card", "Test.Circle", "Test.Payment",
                "Test.Shape", "Test.Shape:union", "Test.Square", "Test.Unit",
            ],
            TypeIds(result));
    }

    [Fact]
    public void A_Type_With_ClientInclude_Stays_For_The_Targets_It_Names()
    {
        const string source = """
            namespace Test
            {
                [ClientInclude] public record Kept(KeptPart Part);
                public record KeptPart(int Id);
                [ClientInclude(Targets = new[] { "dotnet" })] public record KeptForDotNet(int Id);
                public record Gone(int Id);
                // Nothing references it: it was never found, and an include does not go looking for it.
                [ClientInclude] public record Unused(int Id);

                public class FeedHub : Hub
                {
                    public Task<int> Count() => throw null!;
                    [ClientExclude] public Task<Kept> Internal(KeptForDotNet a, Gone b) => throw null!;
                }
            }
            """;

        var typescript = Extract(source, "typescript");
        var dotnet = Extract(source, "dotnet");

        Assert.Equal(["Test.Kept", "Test.KeptPart"], TypeIds(typescript));
        Assert.Equal(["Test.Kept", "Test.KeptForDotNet", "Test.KeptPart"], TypeIds(dotnet));
        var kept = typescript.Model.Types.Single(t => t.Id.Value == "Test.Kept");
        Assert.Equal("Attribute:ClientInclude", kept.Filter.PerTarget["typescript"].Reason);
    }

    [Fact]
    public void An_Include_Entry_That_Is_The_Full_Name_Of_A_Type_Keeps_It()
    {
        var result = Extract(IncludeListSource, config: """
            targets:
              - name: typescript
                include: ["Test.Api.**", "Test.Contracts.**", "Test.Contracts.Audit", "Test.Contracts.Page"]
            """);

        // Audit and the generic Page<T> are named; AuditEntry comes with Audit, which references it.
        Assert.Equal(
            ["Test.Contracts.Audit", "Test.Contracts.AuditEntry", "Test.Contracts.Item", "Test.Contracts.Page<T>"],
            TypeIds(result));
        Assert.Equal("Config:IncludeByName", Reason(result, "Test.Contracts.Audit"));
        Assert.Equal("Config:IncludeByName", Reason(result, "Test.Contracts.Page<T>"));
        Assert.Equal("Config:Include", Reason(result, "Test.Contracts.AuditEntry"));
        Assert.Equal("Config:Include", Reason(result, "Test.Contracts.Item"));
    }

    [Fact]
    public void An_Include_Glob_That_Covers_A_Type_Does_Not_Keep_It()
    {
        var result = Extract(IncludeListSource, config: """
            targets:
              - name: typescript
                include: ["Test.Api.**", "Test.Contracts.**"]
            """);

        Assert.Equal(["Test.Contracts.Item"], TypeIds(result));
    }

    private const string IncludeListSource = """
        namespace Test.Api
        {
            [ApiController, Route("items")]
            public class ItemsController : ControllerBase
            {
                [HttpGet] public ActionResult<Test.Contracts.Item> Get() => throw null!;
                [HttpGet("audit"), ClientExclude] public ActionResult<Test.Contracts.Page<Test.Contracts.Audit>> Audit() => throw null!;
            }
        }
        namespace Test.Contracts
        {
            public record Item(int Id);
            public record Audit(int Id, AuditEntry Last);
            public record AuditEntry(string Text);
            public record Page<T>(T[] Items);
        }
        """;

    [Fact]
    public void With_An_Include_Glob_The_Types_Of_An_Excluded_Controller_Are_Not_Emitted_And_Cannot_Collide()
    {
        var result = Extract("""
            namespace Exp
            {
                public record Item(int Id);

                [ApiController, Route("items")]
                public class ItemsController : ControllerBase
                {
                    [HttpGet] public ActionResult<Item> Get() => throw null!;
                }

                [ApiController, Route("other")]
                public class OtherController : ControllerBase
                {
                    [HttpGet] public ActionResult<Exp.Legacy.Item> Get(Exp.Legacy.Query query) => throw null!;
                }
            }
            namespace Exp.Legacy
            {
                public record Item(string Code, Part Part);
                public record Part(int Id);
                public enum Query { All, Open }
            }
            """, config: """
            targets:
              - name: typescript
                include: ["Exp.**"]
                exclude: ["Exp.OtherController"]
            """);

        Assert.Equal(["Items"], result.Model.Rest.Select(r => r.Name));
        Assert.Equal(["Exp.Item"], TypeIds(result));
    }

    [Fact]
    public void A_Type_A_Header_Parameter_Uses_Is_Emitted_Unless_The_Parameter_Is_Left_Out()
    {
        // A header parameter is a parameter of the client method (#240), so its type is
        // referenced. One that is left out (an object, SW2050) references nothing.
        var result = Extract("""
            namespace Test
            {
                public enum Tenant { A, B }
                public enum Mode { On, Off }
                public enum Zone { North, South }
                public sealed class Scope { public Zone Zone { get; set; } }

                [ApiController, Route("orders")]
                public class OrdersController : ControllerBase
                {
                    [HttpGet] public ActionResult<int> Count([FromHeader] Tenant tenant, [FromHeader] Mode headerMode, [FromQuery] Mode mode, [FromHeader] Scope scope) => throw null!;
                }
            }
            """);

        Assert.Equal(["Test.Mode", "Test.Tenant"], TypeIds(result));
        Assert.Equal(["SW2050 Orders.Count"], Reported(result));
    }

    [Fact]
    public void The_Type_Of_A_Parameter_That_Is_No_Parameter_Of_The_Client_Method_Goes_And_One_That_Fills_A_Placeholder_Stays()
    {
        // #209: 'lost' is read from the route under a name no placeholder has, so it is left out
        // (SW2008). 'mode' is read from the query and also fills the placeholder of its name.
        var result = Extract("""
            namespace Test
            {
                public enum Lost { A, B }
                public enum Mode { On, Off }

                [ApiController, Route("orders")]
                public class OrdersController : ControllerBase
                {
                    [HttpGet("{mode}/{id}")]
                    public ActionResult<int> Count(int id, [FromRoute(Name = "other")] Lost lost, [FromQuery] Mode mode) => throw null!;
                }
            }
            """);

        var operation = Assert.Single(Assert.Single(result.Model.Rest).Operations);
        Assert.Equal(["id", "mode"], operation.Parameters.Select(p => p.Name));
        Assert.Equal("mode", operation.Parameters.Single(p => p.Name == "mode").FillsPlaceholder);
        Assert.Equal(["SW2008 Orders.Count"], Reported(result));
        Assert.Equal(["Test.Mode"], TypeIds(result));
    }

    [Fact]
    public void The_Type_Of_A_Global_Declaration_For_A_Success_Status_Is_Not_Emitted()
    {
        // A global arm is declared for 400 to 599 only (ADR 0032): this one gives no operation
        // an arm, so nothing references its type.
        var result = Extract("""
            namespace Test
            {
                public record Envelope(string Code);
                public record ErrorInfo(string Code);

                [ApiController, Route("orders")]
                public class OrdersController : ControllerBase
                {
                    [HttpGet] public ActionResult<int> Count() => throw null!;
                }

                public static class Startup
                {
                    public static void Configure(Microsoft.Extensions.DependencyInjection.IServiceCollection services)
                        => Microsoft.Extensions.DependencyInjection.MvcServiceCollectionExtensions.AddControllers(services, options =>
                        {
                            options.Filters.Add(new ProducesResponseTypeAttribute(typeof(Envelope), 200));
                            options.Filters.Add(new ProducesResponseTypeAttribute(typeof(ErrorInfo), 500));
                        });
                }
            }
            """);

        Assert.Equal(["Test.ErrorInfo"], TypeIds(result));
    }

    [Fact]
    public void The_Type_Of_A_Global_Arm_Goes_When_The_Target_Has_No_Operation_At_All()
    {
        var result = Extract("""
            namespace Test
            {
                public record ErrorInfo(string Code);
                public record Item(int Id);

                [ApiController, Route("orders")]
                public class OrdersController : ControllerBase
                {
                    [HttpGet] public ActionResult<int> Count() => throw null!;
                }

                public class FeedHub : Hub
                {
                    public Task<Item> Get() => throw null!;
                }
            }
            """, config: """
            responses:
              global:
                - type: Test.ErrorInfo
                  statuses: [400]
            targets:
              - name: typescript
                exclude: ["Test.OrdersController"]
            """);

        Assert.Empty(result.Model.Rest);
        Assert.Equal(["Test.Item"], TypeIds(result));
    }

    [Fact]
    public void Two_Targets_With_Different_Excludes_Each_Get_The_Types_Their_Client_References()
    {
        const string source = """
            namespace Test.Api
            {
                public record Order(int Id);
                public record User(int Id);
                public record Report(int Id);

                [ApiController, Route("orders")]
                public class OrdersController : ControllerBase
                {
                    [HttpGet] public ActionResult<Order> Get() => throw null!;
                    [HttpGet("report"), ClientExclude(Targets = new[] { "admin" })] public ActionResult<Report> Report() => throw null!;
                }
            }
            namespace Test.Api.Admin
            {
                [ApiController, Route("users")]
                public class UsersController : ControllerBase
                {
                    [HttpGet] public ActionResult<Test.Api.User> Get() => throw null!;
                }
            }
            """;
        const string config = """
            targets:
              - name: web
                adapter: vue
                exclude: ["Test.Api.Admin.**"]
              - name: admin
                adapter: vue
            """;

        Assert.Equal(["Test.Api.Order", "Test.Api.Report"], TypeIds(Extract(source, "web", config)));
        Assert.Equal(["Test.Api.Order", "Test.Api.User"], TypeIds(Extract(source, "admin", config)));
    }

    [Fact]
    public void The_Item_Type_Of_A_Left_Out_Streaming_Method_Goes_With_It_Unless_It_Is_Included()
    {
        var result = Extract("""
            namespace A { public record Item(int Id); }
            namespace B { public record Item(string Code); }
            namespace Test
            {
                [ClientInclude] public record Tick(long At);

                public class FeedHub : Hub
                {
                    public Task<A.Item> Get() => throw null!;
                    public IAsyncEnumerable<B.Item> Items() => throw null!;
                    public IAsyncEnumerable<Tick> Ticks() => throw null!;
                }
            }
            """);

        Assert.Equal(["SW3002 FeedHub.Items", "SW3002 FeedHub.Ticks", "SW3006 FeedHub"], Reported(result));
        Assert.Equal(["A.Item", "Test.Tick"], TypeIds(result));
    }

    [Fact]
    public void A_Type_Only_A_Server_Only_Parameter_Or_A_Left_Out_Form_Member_Uses_Is_Not_Emitted()
    {
        var result = Extract("""
            namespace Test
            {
                public class Clock { public int Offset { get; set; } }
                public class UploadForm
                {
                    public IFormFile File { get; set; } = null!;
                    public Kind Kind { get; set; }
                    // A collection of objects: left out of the form (SW2005). A single object is
                    // sent member by member since #294, so its type is emitted.
                    public List<Meta> Metas { get; set; } = null!;
                }
                public class Meta { public string Author { get; set; } = ""; }
                public enum Kind { Photo, Scan }

                [ApiController, Route("files")]
                public class FilesController : ControllerBase
                {
                    [HttpGet] public ActionResult<int> Count([FromServices] Clock clock) => throw null!;
                    [HttpPost] public ActionResult<int> Upload([FromForm] UploadForm form) => throw null!;
                }
            }
            """);

        Assert.Equal(["Test.Kind"], TypeIds(result));
    }

    [Fact]
    public void The_Type_Of_A_Query_Member_That_Is_Not_Sent_Goes_With_The_Member()
    {
        // Filter is only a query object. Its Labels member is not sent (SW2007), so the record
        // does not declare it (#294), and nothing emitted references Label any more.
        var result = Extract("""
            namespace Test
            {
                public class Filter
                {
                    public int Page { get; set; }
                    public List<Label> Labels { get; set; } = new();
                }
                public class Label { public string Text { get; set; } = ""; }

                [ApiController, Route("orders")]
                public class OrdersController : ControllerBase
                {
                    [HttpGet] public ActionResult<int> Count([FromQuery] Filter filter) => throw null!;
                }
            }
            """);

        Assert.Equal(["Test.Filter"], TypeIds(result));
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SW4002");
    }

    [Fact]
    public void A_Warning_About_A_Type_That_Is_Not_Emitted_Is_Not_Reported()
    {
        const string source = """
            namespace Test
            {
                public sealed class OddConverter : JsonStringEnumConverter
                {
                    public OddConverter(bool flag) : base(System.Text.Json.JsonNamingPolicy.CamelCase) { }
                    public OddConverter() : this(true) { }
                }
                [JsonConverter(typeof(OddConverter))] public enum Mode { On, Off }
                public record Settings(Mode Mode);

                [ApiController, Route("settings")]
                public class SettingsController : ControllerBase
                {
                    [HttpGet] public ActionResult<int> Version() => throw null!;
                    [HttpGet("all")__EXCLUDE__] public ActionResult<Settings> Get() => throw null!;
                }
            }
            """;

        var emitted = Extract(source.Replace("__EXCLUDE__", "", StringComparison.Ordinal));
        var excluded = Extract(source.Replace("__EXCLUDE__", ", ClientExclude", StringComparison.Ordinal));

        Assert.Equal(["SW4003 Test.Mode"], Reported(emitted));
        Assert.Empty(Reported(excluded));
        Assert.Empty(excluded.Model.Types);
    }

    [Fact]
    public void A_Well_Known_Type_Only_A_Pruned_Type_References_Is_Not_Emitted()
    {
        var result = Extract("""
            namespace Test
            {
                public class OutOfStock : ProblemDetails { public int Sku { get; set; } }
                public record Report(ProblemDetails Last);

                [ApiController, Route("orders")]
                public class OrdersController : ControllerBase
                {
                    [HttpGet] public ActionResult<int> Count() => throw null!;
                    [HttpGet("a"), ClientExclude] public ActionResult<OutOfStock> A() => throw null!;
                    [HttpGet("b"), ClientExclude] public ActionResult<Report> B() => throw null!;
                }
            }
            """);

        Assert.Empty(result.Model.Types);
    }

    [Fact]
    public void The_Type_Of_A_Global_Arm_Stays_Although_No_Operation_Has_The_Arm()
    {
        // A global 403 adds no arm, it only types the one authorization derives (ADR 0032), and
        // no operation here has one. The type is emitted as before.
        var result = Extract("""
            namespace Test
            {
                public record ErrorInfo(string Code, ErrorDetail Detail);
                public record ErrorDetail(string Text);

                [ApiController, Route("orders")]
                public class OrdersController : ControllerBase
                {
                    [HttpGet] public ActionResult<int> Count() => throw null!;
                }
            }
            """, config: """
            responses:
              global:
                - type: Test.ErrorInfo
                  statuses: [403]
            """);

        Assert.Equal(["Test.ErrorDetail", "Test.ErrorInfo"], TypeIds(result));
    }

    private static IEnumerable<string> TypeIds(ExtractionResult result) => result.Model.Types.Select(t => t.Id.Value);

    private static string Reason(ExtractionResult result, string typeId)
        => result.Model.Types.Single(t => t.Id.Value == typeId).Filter.PerTarget["typescript"].Reason;

    /// <summary>The warnings, without SW1001: these sources register no JSON options.</summary>
    private static IEnumerable<string> Reported(ExtractionResult result)
        => result.Diagnostics.Where(d => d.Code is not ("SW1001" or "SW3008")).Select(d => $"{d.Code} {d.Subject}").Order(StringComparer.Ordinal);

    private static ExtractionResult Extract(string source, string target = "typescript", string? config = null)
    {
        var compilation = CompilationFixture.Build(Usings + source);
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));
        return SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Test",
            Target = target,
            Config = SignWeave.Tests.Shared.TestConfig.WithoutValidationArm(config is null ? null : ConfigLoader.Parse(config)),
        });
    }
}
