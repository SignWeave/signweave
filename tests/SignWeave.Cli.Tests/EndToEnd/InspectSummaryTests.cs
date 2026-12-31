using System.Text.Json;
using System.Text.RegularExpressions;
using SignWeave.Cli.Cli;
using SignWeave.Cli.Commands;
using Xunit;

namespace SignWeave.Cli.Tests.EndToEnd;

/// <summary>
/// #409, ADR 0004 addendum: <c>signweave inspect --summary</c> says how many operations and hubs a
/// target gets and from which controllers. The backend has what makes the number differ from the
/// actions in the source: an action two controllers inherit, a controller one target excludes by a
/// pattern, an action an attribute excludes for the other, a renamed controller, an action that
/// streams, and a controller left without operations.
/// </summary>
public sealed partial class InspectSummaryTests : IClassFixture<InspectSummaryTests.Backend>
{
    public sealed class Backend : IAsyncLifetime
    {
        private readonly BackendFolder _folder = new();

        public string Root => _folder.Root;

        public string Project { get; private set; } = "";

        public string Config { get; private set; } = "";

        public async Task InitializeAsync()
        {
            Project = _folder.Api(program: "builder.Services.AddSignalR();");
            // The attributes are read by their full name, so they can be declared here.
            _folder.Write("Api/Attributes.cs", """
                namespace SignWeave;

                public sealed class ClientExcludeAttribute : Attribute { public string[] Targets { get; set; } = []; }
                public sealed class ClientRenameAttribute(string name) : Attribute { public string Name { get; } = name; }
                """);
            _folder.Write("Api/Controllers.cs", """
                using Microsoft.AspNetCore.Mvc;
                using Microsoft.AspNetCore.SignalR;
                using SignWeave;

                namespace Library.Public
                {
                    public abstract class CatalogController : ControllerBase
                    {
                        [HttpGet] public ActionResult<string[]> List() => Array.Empty<string>();
                    }

                    [ApiController, Route("books")]
                    public sealed class BooksController : CatalogController
                    {
                        [HttpPost] public ActionResult<string> Add(string title) => title;
                        [HttpDelete("{id}"), ClientExclude(Targets = ["app"])] public ActionResult<int> Remove(int id) => id;
                        [HttpGet("feed"), Produces("text/event-stream")] public Task Feed() => Task.CompletedTask;
                    }

                    [ApiController, Route("maps"), ClientRename("Charts")]
                    public sealed class MapsController : CatalogController;

                    [ApiController, Route("idle")]
                    public sealed class IdleController : ControllerBase
                    {
                        [HttpGet, ClientExclude] public ActionResult<int> Get() => 1;
                    }

                    public interface IDeskEvents { Task Called(int number); }

                    public sealed class DeskHub : Hub<IDeskEvents>
                    {
                        public Task Call(int number) => Clients.All.Called(number);
                    }
                }

                // A keyword, which a pattern and the report name without its @.
                namespace Library.@internal
                {
                    [ApiController, Route("shifts")]
                    public sealed class ShiftsController : ControllerBase
                    {
                        [HttpGet] public ActionResult<string[]> List() => Array.Empty<string>();
                        [HttpPost] public ActionResult<string> Plan(string name) => name;
                    }
                }
                """);
            Config = _folder.Write("signweave.yaml", """
                targets:
                  - name: web
                    adapter: typescript
                    output: clients/web
                    exclude: ["Library.internal.**"]
                  - name: app
                    adapter: dotnet
                    output: clients/app
                    exclude: ["Library.Public.DeskHub"]
                """);
            await _folder.RestoreAsync(Project);
        }

        public Task DisposeAsync()
        {
            _folder.Dispose();
            return Task.CompletedTask;
        }
    }

    private readonly Backend _backend;

    public InspectSummaryTests(Backend backend) => _backend = backend;

    private async Task<string> SummaryAsync(bool json)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var exit = await InspectCommand.RunAsync(
            new CliOptions { Command = "inspect", Project = _backend.Project, Config = _backend.Config, Summary = true, Json = json }, stdout, stderr);
        Assert.True(exit == 0, stderr.ToString());
        return stdout.ToString().Replace("\r\n", "\n", StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_Text_Has_The_Counts_Of_Each_Target_And_A_Line_Per_Controller()
        => Assert.Equal(
            """
            Target 'web' (typescript): 5 operations, 1 hub
                 4  Library.Public.BooksController
                 1  Library.Public.MapsController as Charts

            Target 'app' (dotnet): 6 operations, 0 hubs
                 3  Library.Public.BooksController
                 1  Library.Public.MapsController as Charts
                 2  Library.internal.ShiftsController

            """.Replace("\r\n", "\n", StringComparison.Ordinal),
            await SummaryAsync(json: false));

    [Fact]
    public async Task The_Json_Has_The_Documented_Shape()
    {
        using var document = JsonDocument.Parse(await SummaryAsync(json: true));

        var web = document.RootElement.GetProperty("targets")[0];
        Assert.Equal(["target", "adapter", "operations", "hubs", "controllers"], web.EnumerateObject().Select(p => p.Name));
        Assert.Equal("web", web.GetProperty("target").GetString());
        Assert.Equal("typescript", web.GetProperty("adapter").GetString());
        Assert.Equal(5, web.GetProperty("operations").GetInt32());
        Assert.Equal(1, web.GetProperty("hubs").GetInt32());
        var controllers = web.GetProperty("controllers").EnumerateArray().ToList();
        Assert.Equal(["controller", "operations"], controllers[0].EnumerateObject().Select(p => p.Name));
        Assert.Equal(["controller", "renamedTo", "operations"], controllers[1].EnumerateObject().Select(p => p.Name));
        Assert.Equal("Library.Public.MapsController", controllers[1].GetProperty("controller").GetString());
        Assert.Equal("Charts", controllers[1].GetProperty("renamedTo").GetString());
        Assert.Equal(1, controllers[1].GetProperty("operations").GetInt32());
    }

    [Fact]
    public async Task The_Counts_Are_Those_Of_The_Generated_Clients()
    {
        var stderr = new StringWriter();
        var exit = await GenerateCommand.RunAsync(new CliOptions { Project = _backend.Project, Config = _backend.Config }, new StringWriter(), stderr);
        Assert.True(exit == 0, stderr.ToString());
        string Generated(string file) => File.ReadAllText(Path.Combine(_backend.Root, "clients", file.Replace('/', Path.DirectorySeparatorChar)));

        // Every operation has a member with its URL in both families, the one that streams included.
        var web = MembersPerClient(TypeScriptClient(), TypeScriptMember(), Generated("web/rest-client.ts"));
        var app = MembersPerClient(DotNetClient(), DotNetMember(), Generated("app/Rest/RestClients.cs"));

        using var document = JsonDocument.Parse(await SummaryAsync(json: true));
        var targets = document.RootElement.GetProperty("targets");
        Assert.Equal(web, OperationsPerClient(targets[0]));
        Assert.Equal(app, OperationsPerClient(targets[1]));
        Assert.Equal(web.Values.Sum(), targets[0].GetProperty("operations").GetInt32());
        Assert.Equal(app.Values.Sum(), targets[1].GetProperty("operations").GetInt32());

        Assert.Equal(TypeScriptHub().Count(Generated("web/hub-client.ts")), targets[0].GetProperty("hubs").GetInt32());
        Assert.Equal(DotNetClient().Count(Generated("app/Hubs/HubClients.cs")), targets[1].GetProperty("hubs").GetInt32());
    }

    private static SortedDictionary<string, int> MembersPerClient(Regex client, Regex member, string source)
        => new(client.Matches(source).ToDictionary(m => m.Groups["name"].Value, m => member.Count(m.Groups["body"].Value)), StringComparer.Ordinal);

    /// <summary>The operations by the name the controller's client has.</summary>
    private static SortedDictionary<string, int> OperationsPerClient(JsonElement target)
        => new(target.GetProperty("controllers").EnumerateArray().ToDictionary(
            c => c.TryGetProperty("renamedTo", out var name)
                ? name.GetString()!
                : c.GetProperty("controller").GetString()!.Split('.')[^1].Replace("Controller", "", StringComparison.Ordinal),
            c => c.GetProperty("operations").GetInt32()), StringComparer.Ordinal);

    [GeneratedRegex(@"^export interface (?<name>\w+)ClientWithUrls [^\n]*\{\n(?<body>.*?)^\}", RegexOptions.Multiline | RegexOptions.Singleline)]
    private static partial Regex TypeScriptClient();

    [GeneratedRegex(@"^    \w+: .*\{ url\(", RegexOptions.Multiline)]
    private static partial Regex TypeScriptMember();

    [GeneratedRegex(@"^export interface \w+HubClient ", RegexOptions.Multiline)]
    private static partial Regex TypeScriptHub();

    [GeneratedRegex(@"^public interface I(?<name>\w+)Client\b[^\n]*\n\{\n(?<body>.*?)^\}", RegexOptions.Multiline | RegexOptions.Singleline)]
    private static partial Regex DotNetClient();

    [GeneratedRegex(@"^    global::System\.Uri \w+Url\(", RegexOptions.Multiline)]
    private static partial Regex DotNetMember();
}
