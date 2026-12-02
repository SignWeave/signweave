using SignWeave.Core.Diagnostics;
using SignWeave.Generators.TypeScript.Tests.Fixtures;
using SignWeave.Roslyn.Extraction;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Emitters;

/// <summary>
/// #56: what a <c>[ClientRename]</c> on an action, a hub method, a receiver event, a type and a
/// property comes to in the TypeScript client. A method is called by the new name and still
/// reaches the server under the old one; a property keeps its wire name, and a warning says so.
/// </summary>
public sealed class MemberRenameEmissionTests
{
    private const string Source = """
        using System.Threading.Tasks;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.AspNetCore.SignalR;
        using Microsoft.Extensions.DependencyInjection;
        using SignWeave;

        namespace MyApp;

        public static class Startup
        {
            public static void Configure(IServiceCollection services) => services.AddControllers();
        }

        [ClientRename("Article")]
        public sealed class Item
        {
            public int Id { get; set; }
            [ClientRename("DisplayLabel")] public string Title { get; set; } = "";
            public string? Note { get; set; }
        }

        public interface IFeedClient
        {
            [ClientRename("ItemArrived")] Task Pushed(Item item);
        }

        public sealed class FeedHub : Hub<IFeedClient>
        {
            [ClientRename("FetchCount")] public Task<int> GetCount(string filter) => Task.FromResult(0);
        }

        [ApiController, Route("items")]
        public sealed class ItemsController : ControllerBase
        {
            [HttpGet("{id}"), ClientRename("FetchItem")] public ActionResult<Item> Get(int id) => default!;
            [HttpPost, ClientRename("Add")] public ActionResult<Item> Create(Item item) => default!;
            [HttpGet, ClientRename("NetList", Targets = new[] { "dotnet" })] public ActionResult<Item[]> List() => default!;
        }
        """;

    private static readonly Lazy<(IReadOnlyList<EmittedFile> Files, ExtractionResult Extraction)> Generated = new(() =>
    {
        var extraction = SymbolExtractor.ExtractFromCompilation(SourceCompilation.Build(Source), new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "MyApp",
            Target = "typescript",
            // Not what these tests are about: the operations keep the result their action declares.
            Config = SignWeave.Tests.Shared.TestConfig.WithoutValidationArm(),
        });
        return (TypeScriptGenerator.Generate(extraction.Model, new GeneratorOptions { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", EmitBanner = false }), extraction);
    });

    private static string File(string path) => Generated.Value.Files.First(f => f.RelativePath == path).Contents;

    [Fact]
    public void An_Action_Is_Called_By_Its_Rename_And_Requests_The_Same_Route()
    {
        var client = File("rest-client.ts");

        Assert.Contains("fetchItem(id: number, options?: RequestOptions): Promise<ApiResponse<200, Article> | UnexpectedResponse>;", client);
        Assert.Contains("add(body: ArticleInput, options?: RequestOptions): Promise<ApiResponse<200, Article> | UnexpectedResponse>;", client);
        Assert.Contains("path: `/items/${pathSegment(\"id\", id)}`,", client);
        Assert.DoesNotContain(" get(", client);
        Assert.DoesNotContain(" create(", client);
    }

    [Fact]
    public void A_Rename_Scoped_To_Another_Target_Is_Not_Applied()
    {
        Assert.Contains("list(options?: RequestOptions): Promise<ApiResponse<200, Article[]> | UnexpectedResponse>;", File("rest-client.ts"));
        Assert.DoesNotContain("netList", File("rest-client.ts"));
    }

    [Fact]
    public void A_Hub_Method_Is_Called_By_Its_Rename_And_Invokes_The_Servers_Method()
    {
        var hub = File("hub-client.ts");

        Assert.Contains("fetchCount(filter: string): Promise<number>;", hub);
        Assert.Contains("return connection.invoke<number>(\"GetCount\", filter);", hub);
        Assert.DoesNotContain("getCount", hub);
    }

    [Fact]
    public void A_Receiver_Event_Is_Subscribed_By_Its_Rename_And_Listens_To_What_The_Server_Sends()
    {
        var hub = File("hub-client.ts");

        Assert.Contains("onItemArrived(handler: (item: Article) => void): Unsubscribe;", hub);
        Assert.Contains("connection.on(\"Pushed\", wrapped);", hub);
        Assert.Contains("return () => connection.off(\"Pushed\", wrapped);", hub);
        Assert.DoesNotContain("onPushed", hub);
    }

    [Fact]
    public void A_Type_Rename_Names_Both_Shapes()
    {
        var schema = File("schema.ts");

        Assert.Contains("export interface Article {", schema);
        Assert.Contains("export interface ArticleInput {", schema);
        Assert.DoesNotContain("Item", schema);
    }

    [Fact]
    public void A_Property_Keeps_Its_Wire_Name_And_A_Warning_Says_That_The_Rename_Is_Not_Applied()
    {
        var schema = File("schema.ts");

        Assert.Contains("    title: string;", schema);
        Assert.DoesNotContain("displayLabel", schema, StringComparison.OrdinalIgnoreCase);
        var warning = Assert.Single(Generated.Value.Extraction.Diagnostics, d => d.Descriptor.Code.StartsWith("SW4", StringComparison.Ordinal));
        Assert.Equal(DiagnosticCatalog.PropertyRenameNotApplied, warning.Descriptor);
        Assert.Equal("MyApp.Item.Title", warning.Subject);
    }

    [TypeScriptFact]
    public void The_Output_Type_Checks_And_A_Caller_Uses_The_New_Names()
        => TypeScriptCheck.AssertTypeChecks(
        [
            .. Generated.Value.Files.Select(f => (f.RelativePath, f.Contents)),
            ("consumer.ts", """
                import type { HubConnection } from "@microsoft/signalr";
                import { createFeedHubClient } from "./hub-client";
                import { createItemsClient } from "./rest-client";
                import { ok, type HttpAdapter } from "./runtime/http-adapter";
                import type { Article } from "./schema";

                export async function use(adapter: HttpAdapter, connection: HubConnection): Promise<number> {
                    const items = createItemsClient(adapter);
                    const one: Article = await ok(items.fetchItem(1));
                    await items.add({ id: 2, title: one.title });
                    const feed = createFeedHubClient(connection);
                    const off = feed.onItemArrived((item) => void item.title);
                    off();
                    return feed.fetchCount("a");
                }
                """),
        ]);
}
