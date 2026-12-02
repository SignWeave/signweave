using System.Text.Json;
using SignWeave.Config;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #83: an explaining extraction says, for every type, controller, action, hub, hub method and
/// event it considered, whether it is generated and which rule decided it, with where the rule
/// stands; and it changes nothing about the model and the warnings.
/// </summary>
public sealed class FilterExplanationTests
{
    private const string Backend = """
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.AspNetCore.SignalR;
        using SignWeave;
        using System.Threading.Tasks;

        namespace App.Contracts
        {
            public sealed record Item(int Id);
            public sealed record Secret(int Id);
            public sealed record Orphan(int Id);
            [ClientRename("Article")] public sealed record Renamed(int Id);
            public sealed record Configured(int Id);
        }

        namespace App.Api
        {
            [ApiController, Route("items")]
            public sealed class ItemsController : ControllerBase
            {
                [HttpGet] public ActionResult<App.Contracts.Item> Get() => throw null!;
                [ClientExclude, HttpGet("orphan")] public ActionResult<App.Contracts.Orphan> GetOrphan() => throw null!;
                [HttpGet("renamed")] public ActionResult<App.Contracts.Renamed> GetRenamed() => throw null!;
                [HttpGet("configured")] public ActionResult<App.Contracts.Configured> GetConfigured() => throw null!; [HttpGet("live"), Produces("text/event-stream")] public Task Live() => Task.CompletedTask;
            }

            [ClientExclude]
            [ApiController, Route("admin")]
            public sealed class AdminController : ControllerBase
            {
                [HttpGet] public ActionResult<int> Get() => 1;
            }

            [ApiController, Route("legacy")]
            public sealed class LegacyController : ControllerBase
            {
                [HttpGet] public ActionResult<App.Contracts.Secret> Get() => throw null!;
            }

            public interface IFeed { Task Changed(App.Contracts.Item item); }

            public sealed class FeedHub : Hub<IFeed>
            {
                public Task<int> Count() => Task.FromResult(1);
                public Task<T> Echo<T>(T value) => Task.FromResult(value);
                public System.Collections.Generic.IAsyncEnumerable<int> Ticks() => throw null!;
            }
        }
        """;

    private const string Yaml = """
        targets:
          - name: web
            adapter: typescript
            exclude: ["App.Api.Legacy*", "App.Contracts.Secret"]
            renames:
              App.Contracts.Configured: Setting
        """;

    private static ExtractionResult Extract(bool explain)
    {
        var compilation = CompilationFixture.Build(Backend);
        var tree = compilation.SyntaxTrees.First();
        compilation = compilation.ReplaceSyntaxTree(tree, tree.WithFilePath("Backend.cs"));
        return SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "App",
            Target = "web",
            Config = SignWeave.Tests.Shared.TestConfig.WithoutValidationArm(ConfigLoader.Parse(Yaml)),
            Explain = explain,
        });
    }

    private static readonly FilterExplanation Explanation = Extract(explain: true).Explanation!;

    private static ExplainedSymbol Entry(string symbol) => Assert.Single(Explanation.Symbols, s => s.Symbol == symbol);

    [Fact]
    public void Every_Considered_Symbol_Has_An_Entry_With_Its_Status()
    {
        Assert.Equal("web", Explanation.Target);
        Assert.Equal("typescript", Explanation.Adapter);
        Assert.Equal(
            [
                "action App.Api.AdminController.Get excluded",
                "action App.Api.ItemsController.Get generated",
                "action App.Api.ItemsController.GetConfigured generated",
                "action App.Api.ItemsController.GetOrphan excluded",
                "action App.Api.ItemsController.GetRenamed generated",
                "action App.Api.ItemsController.Live generated",
                "action App.Api.LegacyController.Get excluded",
                "controller App.Api.AdminController excluded",
                "controller App.Api.ItemsController generated",
                "controller App.Api.LegacyController excluded",
                "event App.Api.IFeed.Changed generated",
                "hub App.Api.FeedHub generated",
                "hub method App.Api.FeedHub.Count generated",
                "hub method App.Api.FeedHub.Echo left out",
                "hub method App.Api.FeedHub.Ticks left out",
                "type App.Contracts.Configured generated",
                "type App.Contracts.Item generated",
                "type App.Contracts.Orphan left out",
                "type App.Contracts.Renamed generated",
                "type App.Contracts.Secret excluded",
            ],
            Explanation.Symbols.Select(s => $"{s.Kind} {s.Symbol} {s.Status}").Order(StringComparer.Ordinal));
    }

    [Fact]
    public void An_Attribute_Is_Named_With_Where_It_Stands()
    {
        var admin = Entry("App.Api.AdminController");
        Assert.Equal("Attribute:ClientExclude", admin.Rule);
        Assert.Equal("Backend.cs:26", admin.Location);
        Assert.Equal("[ClientExclude] at Backend.cs:26 leaves it out for this target.", admin.Because);

        var orphan = Entry("App.Api.ItemsController.GetOrphan");
        Assert.Equal("Attribute:ClientExclude", orphan.Rule);
        Assert.Equal("Backend.cs:21", orphan.Location);
    }

    [Fact]
    public void A_Config_Pattern_Is_Named()
    {
        var legacy = Entry("App.Api.LegacyController");
        Assert.Equal("Config:Exclude", legacy.Rule);
        Assert.Equal("App.Api.Legacy*", legacy.Pattern);
        Assert.Equal("The pattern 'App.Api.Legacy*' of targets[web].exclude matches it.", legacy.Because);

        Assert.Equal("App.Contracts.Secret", Entry("App.Contracts.Secret").Pattern);
    }

    [Fact]
    public void An_Action_Of_An_Excluded_Controller_Says_Its_Controller_Is_Excluded_And_By_What()
    {
        var admin = Entry("App.Api.AdminController.Get");
        Assert.Equal("excluded", admin.Status);
        Assert.Equal("Inherited", admin.Rule);
        Assert.Equal("Its controller App.Api.AdminController is excluded: [ClientExclude] at Backend.cs:26 leaves it out for this target.", admin.Because);

        var legacy = Entry("App.Api.LegacyController.Get");
        Assert.Equal("App.Api.Legacy*", legacy.Pattern);
        Assert.Equal("Its controller App.Api.LegacyController is excluded: the pattern 'App.Api.Legacy*' of targets[web].exclude matches it.", legacy.Because);
    }

    [Fact]
    public void A_Symbol_Of_A_Referenced_Project_Names_The_Project_And_A_Location_Is_Relative_To_The_Project()
    {
        var root = Path.Combine(Path.GetTempPath(), "explain", "Api");
        var library = CompilationFixture.Build("namespace Lib; [SignWeave.ClientRename(\"Shelf\")] public sealed record LibraryItem(int Id);", "Lib");
        var libraryTree = library.SyntaxTrees.First();
        library = library.ReplaceSyntaxTree(libraryTree, libraryTree.WithFilePath(Path.Combine(root, "..", "Lib", "Items.cs")));
        var entry = Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create(
            "Api",
            [Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText("""
                using Microsoft.AspNetCore.Mvc;
                namespace App.Api;
                [ApiController, Route("items")]
                public sealed class ItemsController : ControllerBase
                {
                    [SignWeave.ClientExclude, HttpGet("hidden")] public ActionResult<int> Hidden() => 1;
                    [HttpGet] public ActionResult<Lib.LibraryItem> Get() => throw null!;
                }
                """, new Microsoft.CodeAnalysis.CSharp.CSharpParseOptions(Microsoft.CodeAnalysis.CSharp.LanguageVersion.CSharp12), Path.Combine(root, "Controllers", "ItemsController.cs"))],
            [.. CompilationFixture.Build("").References, library.ToMetadataReference()],
            new Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions(Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: Microsoft.CodeAnalysis.NullableContextOptions.Enable));

        var explanation = SymbolExtractor.ExtractFromCompilation(entry, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Api",
            Target = "typescript",
            Config = SignWeave.Tests.Shared.TestConfig.WithoutValidationArm(),
            Explain = true,
            ProjectDirectory = root,
        }).Explanation!;

        var item = Assert.Single(explanation.Symbols, s => s.Symbol == "Lib.LibraryItem");
        Assert.Equal("Lib", item.Project);
        Assert.Equal("[ClientRename] at ../Lib/Items.cs:1", item.RenameSource);
        var hidden = Assert.Single(explanation.Symbols, s => s.Symbol == "App.Api.ItemsController.Hidden");
        Assert.Null(hidden.Project);
        Assert.Equal("Controllers/ItemsController.cs:6", hidden.Location);
    }

    [Fact]
    public void A_Member_Without_An_Attribute_Follows_Its_Type()
    {
        var get = Entry("App.Api.ItemsController.Get");
        Assert.Equal("Inherited", get.Rule);
        Assert.Equal("It follows its controller: no attribute and no entry of signweave.yaml decides, and a symbol is included by default.", get.Because);
        Assert.Equal("Default", Entry("App.Api.ItemsController").Rule);
    }

    [Fact]
    public void What_The_Filters_Keep_And_Something_Else_Leaves_Out_Says_What()
    {
        var orphan = Entry("App.Contracts.Orphan");
        Assert.Equal("Unreferenced", orphan.Rule);
        Assert.StartsWith("The filters keep it (no attribute and no entry of signweave.yaml decides", orphan.Because, StringComparison.Ordinal);
        Assert.Contains("nothing generated for the target references it (#176)", orphan.Because, StringComparison.Ordinal);

        var echo = Entry("App.Api.FeedHub.Echo");
        Assert.Equal("Diagnostic", echo.Rule);
        Assert.StartsWith("SW3004: ", Assert.Single(echo.Diagnostics), StringComparison.Ordinal);

        var ticks = Entry("App.Api.FeedHub.Ticks");
        Assert.Equal("Diagnostic", ticks.Rule);
        Assert.StartsWith("SW3002: ", Assert.Single(ticks.Diagnostics), StringComparison.Ordinal);

        // A streaming action has a member with its URL only in the TypeScript family (#272).
        var live = Entry("App.Api.ItemsController.Live");
        Assert.Equal("generated", live.Status);
        Assert.Contains("its member has only its URL and cannot be called (SW2019)", live.Because, StringComparison.Ordinal);
        Assert.StartsWith("SW2019: ", Assert.Single(live.Diagnostics), StringComparison.Ordinal);
    }

    [Fact]
    public void A_Streaming_Action_Is_Generated_With_Its_Url_Only_In_The_DotNet_Client()
    {
        var compilation = CompilationFixture.Build(Backend);
        var explanation = SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "App",
            Target = "dotnet",
            Config = SignWeave.Tests.Shared.TestConfig.WithoutValidationArm(),
            Explain = true,
        }).Explanation!;

        // The .NET client has its …Url method only (#272), as the TypeScript family has url only.
        var live = Assert.Single(explanation.Symbols, s => s.Symbol == "App.Api.ItemsController.Live");
        Assert.Equal("generated", live.Status);
        Assert.Contains("its member has only its URL and cannot be called (SW2019)", live.Because, StringComparison.Ordinal);
        Assert.StartsWith("SW2019: ", Assert.Single(live.Diagnostics), StringComparison.Ordinal);
    }

    [Fact]
    public void A_Rename_Says_Where_It_Comes_From()
    {
        var renamed = Entry("App.Contracts.Renamed");
        Assert.Equal("Article", renamed.RenamedTo);
        Assert.Equal("[ClientRename] at Backend.cs:11", renamed.RenameSource);

        var configured = Entry("App.Contracts.Configured");
        Assert.Equal("Setting", configured.RenamedTo);
        Assert.Equal("targets[web].renames.App.Contracts.Configured", configured.RenameSource);
    }

    [Fact]
    public void Explaining_Changes_Nothing_About_The_Model_And_The_Warnings()
    {
        var plain = Extract(explain: false);
        var explained = Extract(explain: true);

        Assert.Null(plain.Explanation);
        Assert.Equal(Json(plain.Model with { Header = plain.Model.Header with { ExtractedAt = default } }),
            Json(explained.Model with { Header = explained.Model.Header with { ExtractedAt = default } }));
        Assert.Equal(plain.Diagnostics, explained.Diagnostics);
    }

    private static string Json(object value) => JsonSerializer.Serialize(value, value.GetType(), new JsonSerializerOptions { WriteIndented = false });
}
