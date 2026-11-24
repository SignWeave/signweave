using System.Reflection;
using System.Text.Json;
using SignWeave.Generators.DotNet.Tests.Fixtures;
using SignWeave.Roslyn.Extraction;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Emitters;

/// <summary>
/// #56: what a <c>[ClientRename]</c> on an action, a hub method, a receiver event and a property
/// comes to in the .NET client. A method has the new name and still reaches the server under the
/// old one; a property has the new name and still has its wire name, which the real
/// System.Text.Json is asked for.
/// </summary>
public sealed class MemberRenameEmissionTests
{
    private const string Source = """
        using System.Text.Json;
        using System.Text.Json.Serialization;
        using System.Threading.Tasks;
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.AspNetCore.SignalR;
        using Microsoft.Extensions.DependencyInjection;
        using SignWeave;

        namespace MyApp;

        public static class Startup
        {
            public static void Configure(IServiceCollection services)
                => services.AddControllers().AddJsonOptions(o => o.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower);
        }

        public record Entry(int Id, [property: ClientRename("CreatedBy")] string AuthorName);

        public sealed record Item(
            int Id,
            string AuthorName,
            [property: ClientRename("DisplayLabel")] string ItemTitle,
            [property: ClientRename("Code"), JsonPropertyName("sku")] string ArticleNumber,
            [property: ClientRename("TsOnly", Targets = new[] { "typescript" })] string Plain) : Entry(Id, AuthorName);

        public sealed class Search
        {
            [ClientRename("Text")] public string? SearchText { get; set; }
            public Paging? Paging { get; set; }
        }

        public sealed class Upload
        {
            [ClientRename("Caption")] public string? Title { get; set; }
            [ClientRename("Document"), FromForm(Name = "the-file")] public IFormFile? File { get; set; }
            public string? Note { get; set; }
        }

        public sealed class Paging
        {
            [ClientRename("Number")] public int? PageNumber { get; set; }
        }

        public sealed record Notice(string Text);

        // The hub's payload is a type without a renamed member: REST writes snake_case here and
        // the hub does not, and a renamed member of a hub payload would not be renamed then.
        public interface IFeedClient
        {
            [ClientRename("ItemArrived")] Task Pushed(Notice notice);
        }

        public sealed class FeedHub : Hub<IFeedClient>
        {
            [ClientRename("FetchCount")] public Task<int> GetCount(string filter) => Task.FromResult(0);
            [ClientRename("SumAsync")] public Task<int> Total() => Task.FromResult(0);
        }

        [ApiController, Route("items")]
        public sealed class ItemsController : ControllerBase
        {
            [HttpGet("{id}"), ClientRename("FetchItem")] public ActionResult<Item> Get(int id) => default!;
            [HttpGet, ClientRename("Find")] public ActionResult<Item[]> List([FromQuery] Search search) => default!;
            [HttpPost, ClientRename("WebAdd", Targets = new[] { "typescript" })] public ActionResult<Item> Create(Item item) => default!;
            [HttpGet("names"), ClientRename("FetchNamesAsync")] public ActionResult<string[]> Names() => default!;
            [HttpPost("upload")] public ActionResult<int> Send([FromForm] Upload upload) => default!;
        }
        """;

    private static readonly Lazy<(IReadOnlyList<EmittedFile> Files, ExtractionResult Extraction)> Generated = new(() =>
    {
        var extraction = SymbolExtractor.ExtractFromCompilation(SourceCompilation.Build(Source), new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "MyApp",
            Target = "dotnet",
        });
        return (DotNetGenerator.Generate(extraction.Model, new GeneratorOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            RootNamespace = "MyApp.Client",
            EmitBanner = false,
        }), extraction);
    });

    private static readonly Lazy<Assembly> Client = new(() => GeneratedCodeCompiler.CompileWholeClient(Generated.Value.Files));

    private static string File(string path) => Generated.Value.Files.First(f => f.RelativePath == path).Contents;

    [Fact]
    public void Nothing_Is_Reported_For_A_Rename_That_Is_Applied()
        => Assert.DoesNotContain(Generated.Value.Extraction.Diagnostics, d => d.Descriptor.Code.StartsWith("SW4", StringComparison.Ordinal));

    [Fact]
    public void An_Action_Has_Its_Rename_And_Requests_The_Same_Route()
    {
        var rest = File("Rest/RestClients.cs");

        Assert.Contains("global::System.Threading.Tasks.Task<Item> FetchItemAsync(int id,", rest);
        Assert.Contains("FindAsync(Search search,", rest);
        // Scoped to another target.
        Assert.Contains("CreateAsync(Item body,", rest);
        Assert.DoesNotContain("WebAdd", rest);
        Assert.DoesNotContain(" GetAsync(", rest);
    }

    [Fact]
    public void A_New_Name_That_Ends_With_Async_Gets_No_Second_Suffix()
    {
        // A rename is a name like any other: one "Async" (#228).
        var rest = File("Rest/RestClients.cs");
        var hub = Generated.Value.Files.First(f => f.Contents.Contains("class FeedHubClient", StringComparison.Ordinal)).Contents;

        Assert.Contains(" FetchNamesAsync(", rest);
        Assert.DoesNotContain("AsyncAsync", rest);
        Assert.Contains(" SumAsync(", hub);
        Assert.Contains("(\"Total\", ct)", hub);
        Assert.DoesNotContain("AsyncAsync", hub);
    }

    [Fact]
    public void A_Hub_Method_And_A_Receiver_Event_Have_Their_Renames_And_Keep_The_Names_Signalr_Uses()
    {
        var hub = Generated.Value.Files.First(f => f.Contents.Contains("class FeedHubClient", StringComparison.Ordinal)).Contents;

        Assert.Contains("FetchCountAsync(string filter,", hub);
        Assert.Contains("_connection.InvokeAsync<int>(\"GetCount\", filter, ct)", hub);
        Assert.Contains("global::System.IDisposable OnItemArrived(", hub);
        Assert.Contains("(\"Pushed\", handler);", hub);
        Assert.DoesNotContain("GetCountAsync", hub);
        Assert.DoesNotContain("OnPushed", hub);
    }

    [Fact]
    public void A_Property_Has_Its_Client_Name_And_Says_Its_Wire_Name()
    {
        var contracts = File("Contracts.cs");

        Assert.Contains("public record Entry(int Id, [property: global::System.Text.Json.Serialization.JsonPropertyName(\"author_name\")] string CreatedBy);", contracts);
        // A base's property is forwarded under the name the base has it, and declared once.
        Assert.Contains(
            "public sealed record Item(int Id, string CreatedBy, "
            + "[property: global::System.Text.Json.Serialization.JsonPropertyName(\"item_title\")] string DisplayLabel, "
            + "[property: global::System.Text.Json.Serialization.JsonPropertyName(\"sku\")] string Code, "
            + "string Plain) : Entry(Id, CreatedBy);",
            contracts);
    }

    [Fact]
    public void A_Query_Member_Is_Read_From_The_Renamed_Property_And_Sent_Under_The_Key_The_Server_Reads()
    {
        var rest = File("Rest/RestClients.cs");

        Assert.Contains("if (search.Text is not null)", rest);
        Assert.Contains("\"SearchText=\"", rest);
        Assert.Contains("if (search.Paging.Number is not null)", rest);
        Assert.Contains("\"Paging.PageNumber=\"", rest);
    }

    [Fact]
    public void A_Form_Member_Has_Its_Client_Name_And_Is_Sent_Under_Its_Form_Key()
    {
        var rest = File("Rest/RestClients.cs");

        Assert.Contains("public sealed record ItemsSendForm(string? Caption = null, FileUpload? Document = null, string? Note = null);", rest);
        Assert.Contains("new global::System.Net.Http.StringContent(FormValues.Format(form.Caption)), \"title\");", rest);
        Assert.Contains("form.Document?.AddTo(", rest);
        Assert.Contains(", \"the-file\");", rest);
    }

    [Fact]
    public void The_Client_Compiles_And_The_Renamed_Record_Has_The_Wire_Names_The_Server_Writes()
    {
        var item = Client.Value.GetTypes().Single(t => t.Name == "Item");
        var options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
        // What the server writes for the source type under its policy.
        const string Json = """{"id":1,"author_name":"a","item_title":"t","sku":"s","plain":"p"}""";

        var read = JsonSerializer.Deserialize(Json, item, options)!;

        Assert.Equal("a", item.GetProperty("CreatedBy")!.GetValue(read));
        Assert.Equal("t", item.GetProperty("DisplayLabel")!.GetValue(read));
        Assert.Equal("s", item.GetProperty("Code")!.GetValue(read));
        Assert.Null(item.GetProperty("ItemTitle"));
        using var written = JsonDocument.Parse(JsonSerializer.Serialize(read, item, options));
        Assert.Equal(
            ["author_name", "id", "item_title", "plain", "sku"],
            written.RootElement.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
    }
}
