using SignWeave.Core.Diagnostics;
using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #56: <c>[ClientRename]</c> takes effect wherever it can stand, and says so where it cannot:
/// on an action and a hub method it names the client method, on a receiver event the
/// subscription, on a property the member of a client that has names of its own.
/// </summary>
public sealed class MemberRenameTests
{
    private const string Source = """
        using System.Threading.Tasks;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.AspNetCore.SignalR;
        using SignWeave;

        namespace Test;

        public sealed record Item(
            int Id,
            [property: ClientRename("DisplayLabel")] string Title,
            [property: ClientRename("NetOnly", Targets = new[] { "dotnet" })] string Scoped,
            string Plain);

        public interface IFeedClient
        {
            [ClientRename("ItemArrived")] Task Pushed(Item item);
            Task Closed();
        }

        public sealed class FeedHub : Hub<IFeedClient>
        {
            [ClientRename("FetchCount")] public Task<int> GetCount() => Task.FromResult(0);
            public Task Plain() => Task.CompletedTask;
        }

        [ApiController, Route("items")]
        public sealed class ItemsController : ControllerBase
        {
            [HttpGet("{id}"), ClientRename("FetchItem")] public ActionResult<Item> Get(int id) => default!;
            [HttpGet, ClientRename("ListForWeb", Targets = new[] { "typescript" })] public ActionResult<Item[]> List() => default!;
            [HttpPost] public ActionResult<Item> Create(Item item) => default!;
        }
        """;

    private static ExtractionResult Extract(string target, string source = Source)
    {
        var compilation = CompilationFixture.Build(source);
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));
        return SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Test",
            Target = target,
        });
    }

    private static IEnumerable<SignWeaveDiagnostic> RenameWarnings(ExtractionResult result)
        => result.Diagnostics.Where(d => d.Descriptor == DiagnosticCatalog.PropertyRenameNotApplied || d.Descriptor == DiagnosticCatalog.AttributeWithoutEffect);

    [Theory]
    [InlineData("typescript")]
    [InlineData("dotnet")]
    public void An_Action_Is_Named_By_Its_Rename(string target)
    {
        var operations = Extract(target).Model.Rest.Single().Operations.Select(o => o.Name).Order(StringComparer.Ordinal);

        // The rename scoped to "typescript" applies there only.
        Assert.Equal(target == "typescript" ? ["Create", "FetchItem", "ListForWeb"] : ["Create", "FetchItem", "List"], operations);
    }

    [Fact]
    public void A_Hub_Method_Is_Named_By_Its_Rename_And_Keeps_The_Name_Signalr_Calls_It_By()
    {
        var hub = Extract("typescript").Model.Hubs.Single();

        var renamed = hub.ServerMethods.Single(m => m.Name == "FetchCount");
        Assert.Equal("GetCount", renamed.InvocationName);
        Assert.Null(hub.ServerMethods.Single(m => m.Name == "Plain").InvocationName);
    }

    [Fact]
    public void A_Receiver_Event_Is_Named_By_Its_Rename_And_Keeps_The_Name_The_Server_Sends()
    {
        var hub = Extract("dotnet").Model.Hubs.Single();

        Assert.Equal("Pushed", hub.ReceiverMethods.Single(m => m.Name == "ItemArrived").InvocationName);
        Assert.Null(hub.ReceiverMethods.Single(m => m.Name == "Closed").InvocationName);
    }

    [Fact]
    public void A_Property_Has_Its_Client_Name_In_The_Dotnet_Client_And_Keeps_Its_Own()
    {
        var result = Extract("dotnet");
        var item = Assert.IsType<RecordType>(result.Model.Types.Single(t => t.Name == "Item"));

        Assert.Equal("DisplayLabel", item.Fields.Single(f => f.Name == "Title").ClientName);
        Assert.Equal("NetOnly", item.Fields.Single(f => f.Name == "Scoped").ClientName);
        Assert.Null(item.Fields.Single(f => f.Name == "Plain").ClientName);
        Assert.Empty(RenameWarnings(result));
    }

    [Theory]
    [InlineData("typescript")]
    [InlineData("vue")]
    [InlineData("react")]
    public void A_Property_Rename_Is_Not_Applied_In_The_Typescript_Family_And_A_Warning_Says_So(string target)
    {
        var result = Extract(target);
        var item = Assert.IsType<RecordType>(result.Model.Types.Single(t => t.Name == "Item"));

        Assert.All(item.Fields, f => Assert.Null(f.ClientName));
        // Only the rename that names this target: the one scoped to "dotnet" asks nothing of it.
        var warning = Assert.Single(RenameWarnings(result));
        Assert.Equal("SW4004", warning.Descriptor.Code);
        Assert.Equal("Test.Item.Title", warning.Subject);
        Assert.Contains("DisplayLabel", warning.Message);
    }

    // ── A base's members ──

    private const string Inherited = """
        using System.Threading.Tasks;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.AspNetCore.SignalR;
        using SignWeave;
        namespace Test;

        public record Entry(int Id, [property: ClientRename("CreatedBy")] string AuthorName);
        public sealed record Item(int Id, string AuthorName, [property: ClientRename("Label")] string Title) : Entry(Id, AuthorName);

        public abstract class BaseController : ControllerBase
        {
            [HttpGet("ping"), ClientRename("Probe")] public ActionResult<int> Ping() => default!;
        }

        [ApiController, Route("items")]
        public sealed class ItemsController : BaseController
        {
            [HttpPost] public ActionResult<Item> Create(Item item) => default!;
        }
        """;

    [Fact]
    public void A_Base_Records_Member_Has_Its_Client_Name_On_The_Base_And_The_Derived_Record_Its_Own()
    {
        var result = Extract("dotnet", Inherited);
        var entry = Assert.IsType<RecordType>(result.Model.Types.Single(t => t.Name == "Entry"));
        var item = Assert.IsType<RecordType>(result.Model.Types.Single(t => t.Name == "Item"));

        Assert.Equal("CreatedBy", entry.Fields.Single(f => f.Name == "AuthorName").ClientName);
        Assert.Equal("Label", item.Fields.Single(f => f.Name == "Title").ClientName);
        Assert.DoesNotContain(item.Fields, f => f.Name == "AuthorName");
        Assert.DoesNotContain(result.Diagnostics, d => d.Descriptor == DiagnosticCatalog.PropertyRenameNotApplied);
    }

    [Fact]
    public void An_Action_A_Controller_Inherits_Is_Named_By_Its_Rename()
    {
        // The attribute stands on the base's method, which is the action of every derived controller (#47).
        var result = Extract("dotnet", Inherited);

        Assert.Contains(result.Model.Rest.Single().Operations, o => o.Name == "Probe");
        Assert.DoesNotContain(result.Diagnostics, d => d.Descriptor == DiagnosticCatalog.AttributeWithoutEffect);
    }

    // ── Overloads (ADR 0028, decisions 8 and 9) ──

    [Theory]
    [InlineData("typescript")]
    [InlineData("dotnet")]
    public void A_Renamed_Overload_Keeps_Its_Rename_And_The_One_That_Is_Left_Keeps_The_Name(string target)
    {
        var result = Extract(target, Controller(
            "[HttpGet] public ActionResult<int> Get() => default!; [HttpGet(\"{id}\"), ClientRename(\"Fetch\")] public ActionResult<int> Get(int id) => default!;"));

        Assert.Equal(["Fetch", "Get"], result.Model.Rest.Single().Operations.Select(o => o.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void An_Overload_Whose_New_Name_Cannot_Be_One_Is_Named_Like_The_Other_Overloads()
    {
        var result = Extract("dotnet", Controller(
            "[HttpGet] public ActionResult<int> Get() => default!; [HttpGet(\"{id}\"), ClientRename(\"fetch-it\")] public ActionResult<int> Get(int id) => default!;"));

        var names = result.Model.Rest.Single().Operations.Select(o => o.Name).ToList();
        Assert.Equal(2, names.Distinct(StringComparer.Ordinal).Count());
        Assert.DoesNotContain("fetch-it", names);
        Assert.Equal("Test.ThingsController.Get", Assert.Single(result.Diagnostics, d => d.Descriptor == DiagnosticCatalog.AttributeWithoutEffect).Subject);
    }

    [Fact]
    public void A_Rename_To_A_Name_The_Overloads_Would_Be_Given_Keeps_It_And_The_Overloads_Step_Aside()
    {
        // Get(int id) would be named GetById by its route. The rename of List pins that name, so
        // the overloads are numbered instead, with SW2016 (ADR 0028).
        var result = Extract("dotnet", Controller(
            "[HttpGet] public ActionResult<int> Get() => default!; [HttpGet(\"{id}\")] public ActionResult<int> Get(int id) => default!; "
            + "[HttpGet(\"all\"), ClientRename(\"GetById\")] public ActionResult<int> List() => default!;"));

        var names = result.Model.Rest.Single().Operations.Select(o => o.Name).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(3, names.Distinct(StringComparer.Ordinal).Count());
        Assert.Contains("GetById", names);
        Assert.Contains(result.Diagnostics, d => d.Descriptor == DiagnosticCatalog.OverloadsNumbered);
    }

    // ── A new name that cannot be one ──

    private static string WithRenames(string type, string property, string action, string hubMethod, string receiver, string controller = "Things") => $$"""
        using System.Threading.Tasks;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.AspNetCore.SignalR;
        using SignWeave;
        namespace Test;

        [ClientRename("{{type}}")] public sealed record Thing(int Id, [property: ClientRename("{{property}}")] string Title);

        public interface IThingClient { [ClientRename("{{receiver}}")] Task Changed(Thing thing); }
        public sealed class ThingHub : Hub<IThingClient>
        {
            [ClientRename("{{hubMethod}}")] public Task<int> Count() => Task.FromResult(0);
        }

        [ApiController, Route("t"), ClientRename("{{controller}}")]
        public sealed class ThingsController : ControllerBase
        {
            [HttpGet, ClientRename("{{action}}")] public ActionResult<Thing> Get() => default!;
        }
        """;

    [Theory]
    [InlineData("typescript")]
    [InlineData("dotnet")]
    public void A_New_Name_That_Is_No_Identifier_Is_Not_Applied_And_Reported(string target)
    {
        var result = Extract(target, WithRenames("in valid", "1st", "fetch-item", "class", "", controller: "My.Things"));

        // Every symbol keeps its own name.
        Assert.Contains(result.Model.Types, t => t.Name == "Thing");
        Assert.All(Assert.IsType<RecordType>(result.Model.Types.Single(t => t.Name == "Thing")).Fields, f => Assert.Null(f.ClientName));
        Assert.Equal("Things", result.Model.Rest.Single().Name);
        Assert.Equal("Get", result.Model.Rest.Single().Operations.Single().Name);
        var hub = result.Model.Hubs.Single();
        Assert.Equal(("Count", null), (hub.ServerMethods.Single().Name, hub.ServerMethods.Single().InvocationName));
        Assert.Equal(("Changed", null), (hub.ReceiverMethods.Single().Name, hub.ReceiverMethods.Single().InvocationName));

        var reported = result.Diagnostics.Where(d => d.Descriptor == DiagnosticCatalog.AttributeWithoutEffect).ToList();
        Assert.Equal(
            // An empty name is no rename at all: the attribute reader takes it for none.
            ["Test.Thing", "Test.Thing.Title", "Test.ThingHub.Count", "Test.ThingsController", "Test.ThingsController.Get"],
            reported.Select(d => d.Subject).Order(StringComparer.Ordinal));
        Assert.Contains("'in valid'", reported.Single(d => d.Subject == "Test.Thing").Message);
        Assert.Contains("is no identifier", reported.Single(d => d.Subject == "Test.Thing").Message);
        Assert.Contains("is a keyword", reported.Single(d => d.Subject == "Test.ThingHub.Count").Message);
        Assert.DoesNotContain(result.Diagnostics, d => d.Descriptor == DiagnosticCatalog.PropertyRenameNotApplied);
    }

    [Theory]
    [InlineData("typescript")]
    [InlineData("dotnet")]
    public void Valid_New_Names_Are_Applied_Everywhere(string target)
    {
        var result = Extract(target, WithRenames("Article", "Label", "Fetch", "Total", "Updated", controller: "Articles"));

        Assert.Contains(result.Model.Types, t => t.Name == "Article");
        Assert.Equal("Articles", result.Model.Rest.Single().Name);
        Assert.Equal("Fetch", result.Model.Rest.Single().Operations.Single().Name);
        Assert.Equal("Total", result.Model.Hubs.Single().ServerMethods.Single().Name);
        Assert.Equal("Updated", result.Model.Hubs.Single().ReceiverMethods.Single().Name);
        Assert.DoesNotContain(result.Diagnostics, d => d.Descriptor == DiagnosticCatalog.AttributeWithoutEffect);
    }

    // ── A new name that another member has ──

    private static string Controller(string actions, string types = "") => $$"""
        using System.Threading.Tasks;
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.AspNetCore.SignalR;
        using SignWeave;
        namespace Test;

        {{types}}

        [ApiController, Route("t")]
        public sealed class ThingsController : ControllerBase
        {
            {{actions}}
        }
        """;

    [Theory]
    // Onto an action that keeps its name.
    [InlineData("typescript", "[HttpGet(\"a\"), ClientRename(\"List\")] public ActionResult<int> Get() => default!; [HttpGet] public ActionResult<int> List() => default!;", "list")]
    [InlineData("dotnet", "[HttpGet(\"a\"), ClientRename(\"List\")] public ActionResult<int> Get() => default!; [HttpGet] public ActionResult<int> List() => default!;", "ListAsync")]
    // Two renames to one name.
    [InlineData("dotnet", "[HttpGet(\"a\"), ClientRename(\"Fetch\")] public ActionResult<int> Get() => default!; [HttpGet, ClientRename(\"Fetch\")] public ActionResult<int> List() => default!;", "FetchAsync")]
    // .NET gives a method one "Async" (#228): Fetch and FetchAsync are one method there.
    [InlineData("dotnet", "[HttpGet(\"a\"), ClientRename(\"FetchAsync\")] public ActionResult<int> Get() => default!; [HttpGet, ClientRename(\"Fetch\")] public ActionResult<int> List() => default!;", "FetchAsync")]
    // TypeScript lowers the first letter of every method name.
    [InlineData("typescript", "[HttpGet(\"a\"), ClientRename(\"list\")] public ActionResult<int> Get() => default!; [HttpGet] public ActionResult<int> List() => default!;", "list")]
    public void A_Rename_Onto_Another_Actions_Name_Is_A_Name_Collision(string target, string actions, string name)
    {
        var failure = Assert.Throws<ExtractionException>(() => Extract(target, Controller(actions)));

        // The error of ADR 0028, decision 9: it names the controller, both routes and the emitted name.
        Assert.Contains("collision", failure.Message);
        Assert.Contains($"'{name}'", failure.Message);
        Assert.Contains("Test.ThingsController", failure.Message);
        Assert.Contains("'GET t'", failure.Message);
        Assert.Contains("'GET t/a'", failure.Message);
        Assert.Contains("[ClientRename", failure.Message);
    }

    [Fact]
    public void Names_That_Differ_Only_In_The_First_Letters_Case_Are_Two_Methods_In_Dotnet()
    {
        var result = Extract("dotnet", Controller(
            "[HttpGet(\"a\"), ClientRename(\"list\")] public ActionResult<int> Get() => default!; [HttpGet] public ActionResult<int> List() => default!;"));

        Assert.Equal(["List", "list"], result.Model.Rest.Single().Operations.Select(o => o.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Two_Actions_Of_One_Name_Without_A_Rename_Are_Named_Apart()
    {
        // Overloads get names of their own (#58), so no rename is needed and nothing collides.
        var result = Extract("dotnet", Controller(
            "[HttpGet(\"a\")] public ActionResult<int> Get(int id) => default!; [HttpGet] public ActionResult<int> Get() => default!;"));

        Assert.Equal(2, result.Model.Rest.Single().Operations.Count);
    }

    [Theory]
    [InlineData("typescript", "[ClientRename(\"Total\")] public Task<int> Count() => default!; public Task<int> Total() => default!;", "Task Changed();", "Total")]
    [InlineData("dotnet", "[ClientRename(\"Total\")] public Task<int> Count() => default!; public Task<int> Total() => default!;", "Task Changed();", "Total")]
    // .NET gives a hub method one "Async" as well (#228).
    [InlineData("dotnet", "[ClientRename(\"TotalAsync\")] public Task<int> Count() => default!; public Task<int> Total() => default!;", "Task Changed();", "TotalAsync")]
    [InlineData("dotnet", "public Task<int> Count() => default!;", "[ClientRename(\"Closed\")] Task Changed(); Task Closed();", "Closed")]
    // In TypeScript a method "onClosed" and the subscription of an event "Closed" are one member.
    [InlineData("typescript", "[ClientRename(\"OnClosed\")] public Task<int> Count() => default!;", "Task Closed();", "onClosed")]
    public void A_Rename_Onto_Another_Hub_Members_Name_Is_A_Name_Collision(string target, string hubMethods, string events, string name)
    {
        var source = Controller("[HttpGet] public ActionResult<int> Get() => default!;",
            $"public interface IThingClient {{ {events} }} public sealed class ThingHub : Hub<IThingClient> {{ {hubMethods} }}");

        var failure = Assert.Throws<ExtractionException>(() => Extract(target, source));

        Assert.Contains("collision", failure.Message);
        Assert.Contains($"'{name}'", failure.Message);
        Assert.Contains("Thing", failure.Message);
    }

    [Theory]
    [InlineData("public sealed record Thing([property: ClientRename(\"Plain\")] string Title, string Plain);", "'Plain'")]
    [InlineData("public sealed record Thing([property: ClientRename(\"Same\")] string Title, [property: ClientRename(\"Same\")] string Plain);", "'Same'")]
    [InlineData("public sealed record Thing([property: ClientRename(\"Thing\")] string Title, string Plain);", "'Thing'")]
    // A member the record inherits takes part.
    [InlineData("public record Entry(int Id); public sealed record Thing(int Id, [property: ClientRename(\"Id\")] string Title) : Entry(Id);", "'Id'")]
    [InlineData("public record Entry([property: ClientRename(\"Title\")] int Id); public sealed record Thing(int Id, string Title) : Entry(Id);", "'Title'")]
    public void A_Property_Rename_Onto_Another_Members_Name_Is_A_Name_Collision_In_Dotnet(string types, string name)
    {
        var source = Controller("[HttpPost] public ActionResult<Thing> Send(Thing thing) => default!;", types);

        var failure = Assert.Throws<ExtractionException>(() => Extract("dotnet", source));

        Assert.Contains("collision", failure.Message);
        Assert.Contains(name, failure.Message);
        Assert.Contains("Test.Thing", failure.Message);
        // The TypeScript family does not apply the rename, so nothing collides there.
        Assert.NotNull(Extract("typescript", source).Model);
    }

    // ── A type in a hub payload, where the hub writes other names than the REST serializer ──

    private static string TwoSurfaces(string restPolicy, string property) => $$"""
        using System.Text.Json;
        using System.Text.Json.Serialization;
        using System.Threading.Tasks;
        using Microsoft.AspNetCore.Builder;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.AspNetCore.SignalR;
        using Microsoft.Extensions.DependencyInjection;
        using SignWeave;
        namespace Test;

        public static class Startup
        {
            public static void Configure(IServiceCollection services)
            {
                services.AddControllers().AddJsonOptions(o => o.JsonSerializerOptions.PropertyNamingPolicy = {{restPolicy}});
                services.AddSignalR();
            }
        }

        public sealed record Person(int Id, {{property}} string FirstName, Address Home);
        public sealed record Address([property: ClientRename("Town")] string CityName);
        public sealed record Invoice([property: ClientRename("Sum")] decimal TotalAmount);

        public interface IPeopleClient { Task Joined(Person person); }
        public sealed class PeopleHub : Hub<IPeopleClient> { }

        [ApiController, Route("p")]
        public sealed class PeopleController : ControllerBase
        {
            [HttpPost] public ActionResult<Person> Add(Person person) => default!;
            [HttpPost("i")] public ActionResult<Invoice> Bill(Invoice invoice) => default!;
        }
        """;

    private static string? ClientName(ExtractionResult result, string type, string field)
        => Assert.IsType<RecordType>(result.Model.Types.Single(t => t.Name == type)).Fields.Single(f => f.Name == field).ClientName;

    [Fact]
    public void A_Rename_Is_Not_Applied_On_A_Hub_Payloads_Member_Whose_Wire_Name_Differs_Between_The_Surfaces()
    {
        // REST writes first_name, the hub firstName. One [JsonPropertyName] cannot say both.
        var result = Extract("dotnet", TwoSurfaces("JsonNamingPolicy.SnakeCaseLower", "[property: ClientRename(\"GivenName\")]"));

        Assert.Null(ClientName(result, "Person", "FirstName"));
        // Reached through a member of the payload.
        Assert.Null(ClientName(result, "Address", "CityName"));
        // No hub names it.
        Assert.Equal("Sum", ClientName(result, "Invoice", "TotalAmount"));

        var warnings = result.Diagnostics.Where(d => d.Descriptor == DiagnosticCatalog.PropertyRenameNotApplied).ToList();
        Assert.Equal(["Test.Address.CityName", "Test.Person.FirstName"], warnings.Select(w => w.Subject).Order(StringComparer.Ordinal));
        Assert.All(warnings, w => Assert.Contains("hub", w.Message));
        Assert.Contains("first_name", warnings.Single(w => w.Subject == "Test.Person.FirstName").Message);
        Assert.Contains("firstName", warnings.Single(w => w.Subject == "Test.Person.FirstName").Message);
    }

    [Theory]
    // Both surfaces write the same name.
    [InlineData("JsonNamingPolicy.CamelCase", "[property: ClientRename(\"GivenName\")]")]
    // An explicit name is the same on every surface.
    [InlineData("JsonNamingPolicy.SnakeCaseLower", "[property: ClientRename(\"GivenName\"), JsonPropertyName(\"given\")]")]
    public void A_Rename_On_A_Hub_Payloads_Member_Is_Applied_Where_Both_Surfaces_Write_One_Name(string restPolicy, string property)
    {
        var result = Extract("dotnet", TwoSurfaces(restPolicy, property));

        Assert.Equal("GivenName", ClientName(result, "Person", "FirstName"));
        Assert.DoesNotContain(result.Diagnostics, d => d.Subject == "Test.Person.FirstName");
    }

    // ── A property of a form's DTO ──

    private const string FormSource = """
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Mvc;
        using SignWeave;
        namespace Test;

        public sealed class Upload
        {
            [ClientRename("Caption")] public string? Title { get; set; }
            [ClientRename("Document"), FromForm(Name = "the-file")] public IFormFile? File { get; set; }
            [ClientExclude] public string? Note { get; set; }
        }

        [ApiController, Route("u")]
        public sealed class UploadsController : ControllerBase
        {
            [HttpPost] public ActionResult<int> Send([FromForm] Upload upload) => default!;
        }
        """;

    [Fact]
    public void A_Form_Member_Has_Its_Client_Name_In_Dotnet_And_Keeps_Its_Form_Key()
    {
        var result = Extract("dotnet", FormSource);
        var fields = result.Model.Rest.Single().Operations.Single().Form!.Fields;

        Assert.Equal([("title", "Caption"), ("the-file", "Document"), ("note", null)], fields.Select(f => (f.Name, f.ClientName)));
        Assert.DoesNotContain(result.Diagnostics, d => d.Descriptor == DiagnosticCatalog.PropertyRenameNotApplied);
        // An include or an exclude has no effect on a form member either.
        Assert.Equal("Test.Upload.Note", Assert.Single(result.Diagnostics, d => d.Descriptor == DiagnosticCatalog.AttributeWithoutEffect).Subject);
    }

    [Fact]
    public void A_Form_Member_Is_Not_Renamed_In_The_Typescript_Family_And_A_Warning_Says_So()
    {
        var result = Extract("typescript", FormSource);

        Assert.All(result.Model.Rest.Single().Operations.Single().Form!.Fields, f => Assert.Null(f.ClientName));
        Assert.Equal(
            ["Test.Upload.File", "Test.Upload.Title"],
            result.Diagnostics.Where(d => d.Descriptor == DiagnosticCatalog.PropertyRenameNotApplied).Select(d => d.Subject).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_Form_Members_Rename_Onto_Another_Members_Name_Is_A_Name_Collision()
    {
        var source = FormSource.Replace("ClientRename(\"Caption\")", "ClientRename(\"Note\")", StringComparison.Ordinal);

        var failure = Assert.Throws<ExtractionException>(() => Extract("dotnet", source));

        Assert.Contains("'Note'", failure.Message);
        Assert.Contains("Uploads.Send", failure.Message);
    }

    [Theory]
    [InlineData("typescript")]
    [InlineData("dotnet")]
    public void An_Attribute_Where_It_Has_No_Effect_Is_Reported(string target)
    {
        var result = Extract(target, """
            using System.Threading.Tasks;
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.AspNetCore.SignalR;
            using SignWeave;
            namespace Test;

            public sealed class Thing
            {
                [ClientExclude] public string? Hidden { get; set; }
                [ClientInclude] public string? Shown { get; set; }
                [ClientRename("Helper")] public string Describe() => "";
                [ClientRename("Count")] public static int Total { get; set; }
            }

            [ClientRename("IEvents")] public interface IThingClient { Task Changed(); }
            public sealed class ThingHub : Hub<IThingClient> { }

            [ApiController, Route("t")]
            public sealed class ThingsController : ControllerBase
            {
                [ClientRename("Tenant")] public string? TenantId { get; set; }
                [HttpGet] public ActionResult<Thing> Get() => default!;
                [NonAction, ClientRename("Internal")] public void Reset() { }
            }
            """);

        var subjects = result.Diagnostics.Where(d => d.Descriptor == DiagnosticCatalog.AttributeWithoutEffect).Select(d => d.Subject).Order(StringComparer.Ordinal);
        Assert.Equal(
            [
                "Test.IThingClient", "Test.Thing.Describe", "Test.Thing.Hidden", "Test.Thing.Shown", "Test.Thing.Total",
                "Test.ThingsController.Reset", "Test.ThingsController.TenantId",
            ],
            subjects);
        Assert.All(result.Diagnostics.Where(d => d.Descriptor == DiagnosticCatalog.AttributeWithoutEffect), d => Assert.Equal("SW4005", d.Descriptor.Code));
    }

    [Fact]
    public void A_Rename_That_Takes_Effect_Is_Not_Reported()
    {
        var result = Extract("dotnet", """
            using Microsoft.AspNetCore.Mvc;
            using SignWeave;
            namespace Test;

            [ClientRename("Article")] public sealed record Item(int Id, [property: ClientRename("Label")] string Title);
            [ClientRename("Level")] public enum Rank { Low, High }
            // Nothing references it, so it is not emitted: the rename is not wrong, only unused.
            [ClientRename("Spare")] public sealed record Unused([property: ClientRename("X")] int Value);

            [ApiController, Route("items"), ClientRename("Articles")]
            public sealed class ItemsController : ControllerBase
            {
                [HttpGet, ClientRename("Fetch")] public ActionResult<Item> Get(Rank rank) => default!;
            }

            // Excluded with its members: their attributes ask nothing of this target.
            [ApiController, Route("admin"), ClientExclude]
            public sealed class AdminController : ControllerBase
            {
                [HttpGet, ClientRename("Fetch")] public ActionResult<Item> Get() => default!;
            }
            """);

        Assert.Empty(RenameWarnings(result));
        Assert.Equal("Articles", result.Model.Rest.Single().Name);
        Assert.Contains(result.Model.Types, t => t.Name == "Article");
        Assert.Contains(result.Model.Types, t => t.Name == "Level");
    }

    /// <summary>
    /// #271: <c>[ClientRename]</c> and <c>[ClientExclude]</c> are read on the action a controller
    /// serves, which is the last override. On the overridden method they reach a controller that
    /// inherits it and not one that overrides it, and SW4005 says so, as for <c>[ClientQuery]</c>
    /// (#265). Which declaration is read is unchanged.
    /// </summary>
    [Theory]
    [InlineData("typescript")]
    [InlineData("dotnet")]
    public void A_Rename_Or_An_Exclude_On_An_Overridden_Action_Does_Not_Reach_The_Override_And_Says_So(string target)
    {
        var result = Extract(target, """
            using System.Threading.Tasks;
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.AspNetCore.SignalR;
            using SignWeave;
            namespace Test;

            public abstract class CrudController : ControllerBase
            {
                [HttpGet("one"), ClientRename("Fetch")] public virtual int One() => 1;
                [HttpGet("two"), ClientExclude] public virtual int Two() => 2;
                [HttpGet("three"), ClientRename("Kept")] public virtual int Three() => 3;
            }

            [ApiController, Route("a")]
            public sealed class AController : CrudController
            {
                public override int One() => 10;
                public override int Two() => 20;
                [ClientRename("Kept")] public override int Three() => 30;
            }

            [ApiController, Route("b")]
            public sealed class BController : CrudController { }

            // No controller serves the base's own method: only the override is an action.
            public abstract class ReadController : ControllerBase
            {
                [HttpGet("x"), ClientRename("Fetch")] public abstract int X();
                [HttpGet("y"), ClientExclude] public abstract int Y();
            }

            [ApiController, Route("c")]
            public sealed class CController : ReadController
            {
                public override int X() => 1;
                public override int Y() => 2;
            }

            public abstract class BaseHub : Hub
            {
                [ClientRename("Fetch")] public virtual Task<int> Count() => Task.FromResult(1);
                [ClientExclude] public virtual Task Hidden() => Task.CompletedTask;
            }

            public sealed class FeedHub : BaseHub
            {
                public override Task<int> Count() => Task.FromResult(2);
                public override Task Hidden() => Task.CompletedTask;
            }
            """);

        // Which declaration is read is unchanged: the override's own attributes.
        var operations = result.Model.Rest.ToDictionary(r => r.Name, r => r.Operations.Select(o => o.Name).Order(StringComparer.Ordinal).ToList());
        Assert.Equal(["Kept", "One", "Two"], operations["A"]);
        Assert.Equal(["Fetch", "Kept"], operations["B"]);
        Assert.Equal(["X", "Y"], operations["C"]);
        Assert.Equal(["Count", "Hidden"], result.Model.Hubs.Single().ServerMethods.Select(m => m.Name).Order(StringComparer.Ordinal));

        var warnings = result.Diagnostics.Where(d => d.Descriptor == DiagnosticCatalog.AttributeWithoutEffect)
            .ToDictionary(d => d.Subject, d => d.Message);
        Assert.Equal(
            ["Test.BaseHub.Count", "Test.BaseHub.Hidden", "Test.CrudController.One", "Test.CrudController.Two", "Test.ReadController.X", "Test.ReadController.Y"],
            warnings.Keys.Order(StringComparer.Ordinal));
        Assert.StartsWith("[ClientRename] on this method does not reach its override in Test.AController, ", warnings["Test.CrudController.One"], StringComparison.Ordinal);
        Assert.StartsWith("[ClientExclude] on this method does not reach its override in Test.AController, ", warnings["Test.CrudController.Two"], StringComparison.Ordinal);
        Assert.StartsWith("[ClientRename] on this method does not reach its override in Test.CController, ", warnings["Test.ReadController.X"], StringComparison.Ordinal);
        Assert.StartsWith("[ClientExclude] on this method does not reach its override in Test.CController, ", warnings["Test.ReadController.Y"], StringComparison.Ordinal);
        Assert.StartsWith("[ClientRename] on this method does not reach its override in Test.FeedHub, ", warnings["Test.BaseHub.Count"], StringComparison.Ordinal);
        Assert.StartsWith("[ClientExclude] on this method does not reach its override in Test.FeedHub, ", warnings["Test.BaseHub.Hidden"], StringComparison.Ordinal);
        Assert.All(warnings.Values, m => Assert.EndsWith("Put the attribute on the override as well.", m, StringComparison.Ordinal));
    }
}
