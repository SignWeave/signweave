using SignWeave.Config;
using SignWeave.Core.Diagnostics;
using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;
using OperationKind = SignWeave.Core.IR.OperationKind;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #265, ADR 0039: every operation is a query or a mutation. The HTTP method is the default
/// (the safe methods GET, HEAD and OPTIONS are queries), <c>[ClientQuery]</c> and
/// <c>[ClientMutation]</c> on the action win, and the <c>operations</c> patterns of
/// <c>signweave.yaml</c> come between; what repeats the default, contradicts itself or matches
/// nothing is reported.
/// </summary>
public sealed class OperationKindTests
{
    private const string Usings = """
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.AspNetCore.SignalR;
        using SignWeave;
        using System.Threading.Tasks;

        """;

    private static ExtractionResult Extract(string source, string? yaml = null, bool explain = false)
    {
        var compilation = CompilationFixture.Build(Usings + source);
        var tree = compilation.SyntaxTrees.First();
        compilation = compilation.ReplaceSyntaxTree(tree, tree.WithFilePath("Backend.cs"));
        return SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "App",
            Target = "typescript",
            Config = yaml is null ? null : ConfigLoader.Parse(yaml),
            Explain = explain,
        });
    }

    private static Dictionary<string, OperationKind> Kinds(ExtractionResult result)
        => result.Model.Rest.SelectMany(r => r.Operations.Select(o => (Key: $"{r.Name}.{o.Name}", o.Kind))).ToDictionary(p => p.Key, p => p.Kind);

    private static IEnumerable<SignWeaveDiagnostic> Of(ExtractionResult result, DiagnosticDescriptor descriptor)
        => result.Diagnostics.Where(d => d.Descriptor == descriptor);

    private const string Verbs = """
        namespace App.Api
        {
            [ApiController, Route("items")]
            public sealed class ItemsController : ControllerBase
            {
                [HttpGet] public int List() => 1;
                [HttpHead("head")] public void Head() { }
                [HttpOptions("options")] public void Options() { }
                [HttpPost] public void Create() { }
                [HttpPut("{id}")] public void Replace(int id) { }
                [HttpPatch("{id}")] public void Update(int id) { }
                [HttpDelete("{id}")] public void Remove(int id) { }
                [AcceptVerbs("GET", "POST", Route = "both")] public int Both() => 1;
                [AcceptVerbs("POST", "GET", Route = "both-post-first")] public int BothPostFirst() => 1;
            }
        }
        """;

    [Fact]
    public void The_Http_Method_Is_The_Default_Safe_Methods_Are_Queries()
    {
        var result = Extract(Verbs);

        Assert.Equal(
            new Dictionary<string, OperationKind>
            {
                ["Items.List"] = OperationKind.Query,
                ["Items.Head"] = OperationKind.Query,
                ["Items.Options"] = OperationKind.Query,
                ["Items.Create"] = OperationKind.Mutation,
                ["Items.Replace"] = OperationKind.Mutation,
                ["Items.Update"] = OperationKind.Mutation,
                ["Items.Remove"] = OperationKind.Mutation,
                // An action with several methods is one operation, for its first route (SW2014).
                ["Items.Both"] = OperationKind.Query,
                ["Items.BothPostFirst"] = OperationKind.Mutation,
            },
            Kinds(result));
        Assert.Equal(RestMethod.Post, result.Model.Rest[0].Operations.Single(o => o.Name == "BothPostFirst").Method);
    }

    [Fact]
    public void An_Operation_Built_Without_A_Kind_Has_That_Of_Its_Method()
    {
        RestOperation Build(RestMethod method) => new()
        {
            Name = "X",
            Method = method,
            Path = "",
            Parameters = [],
            Responses = [],
            Filter = new FilterMetadata { PerTarget = new Dictionary<string, FilterDecision>() },
        };

        Assert.Equal(OperationKind.Query, Build(RestMethod.Get).Kind);
        Assert.Equal(OperationKind.Mutation, Build(RestMethod.Post).Kind);
        Assert.Equal(OperationKind.Query, (Build(RestMethod.Post) with { Kind = OperationKind.Query }).Kind);
    }

    private const string Attributed = """
        namespace App.Api
        {
            [ApiController, Route("items")]
            public sealed class ItemsController : ControllerBase
            {
                [HttpPost("search"), ClientQuery] public int Search() => 1;
                [HttpGet("accept"), ClientMutation] public void Accept() { }
                [HttpGet("list"), ClientQuery] public int List() => 1;
                [HttpDelete("{id}"), ClientMutation] public void Remove(int id) { }
                [HttpPut("{id}"), ClientQuery] public int Preview(int id) => 1;
                [HttpPatch("{id}"), ClientQuery] public int Check(int id) => 1;
            }
        }
        """;

    [Fact]
    public void The_Attributes_Win_Over_The_Method()
    {
        var kinds = Kinds(Extract(Attributed));

        Assert.Equal(OperationKind.Query, kinds["Items.Search"]);
        Assert.Equal(OperationKind.Mutation, kinds["Items.Accept"]);
        Assert.Equal(OperationKind.Query, kinds["Items.List"]);
        Assert.Equal(OperationKind.Mutation, kinds["Items.Remove"]);
    }

    [Fact]
    public void An_Attribute_That_Repeats_The_Method_Is_SW2034()
    {
        var result = Extract(Attributed);

        Assert.Equal(
            [
                ("Items.List", "[ClientQuery] has no effect: a GET action is a query by default. Remove the attribute."),
                ("Items.Remove", "[ClientMutation] has no effect: a DELETE action is a mutation by default. Remove the attribute."),
            ],
            Of(result, DiagnosticCatalog.ClassificationRepeatsMethod).Select(d => (d.Subject, d.Message)).OrderBy(t => t.Subject, StringComparer.Ordinal));
    }

    [Fact]
    public void A_Query_On_Put_Patch_Or_Delete_Is_SW2035_And_Obeyed()
    {
        var result = Extract(Attributed);

        Assert.Equal(["Items.Check", "Items.Preview"], Of(result, DiagnosticCatalog.QueryWithUnsafeMethod).Select(d => d.Subject).Order(StringComparer.Ordinal));
        Assert.StartsWith("[ClientQuery] classifies a PUT action as a query", Of(result, DiagnosticCatalog.QueryWithUnsafeMethod).Single(d => d.Subject == "Items.Preview").Message);
        Assert.Equal(OperationKind.Query, Kinds(result)["Items.Preview"]);
        Assert.Equal(OperationKind.Query, Kinds(result)["Items.Check"]);
        // A query on POST is what the attribute is for.
        Assert.DoesNotContain(Of(result, DiagnosticCatalog.QueryWithUnsafeMethod), d => d.Subject == "Items.Search");
    }

    [Fact]
    public void Both_Attributes_On_One_Action_Fail_The_Extraction()
    {
        var error = Assert.Throws<ExtractionException>(() => Extract("""
            namespace App.Api
            {
                [ApiController, Route("items")]
                public sealed class ItemsController : ControllerBase
                {
                    [HttpPost("search"), ClientQuery, ClientMutation] public int Search() => 1;
                }
            }
            """));

        Assert.Contains("App.Api.ItemsController.Search has [ClientQuery] and [ClientMutation]", error.Message);
    }

    private const string Configured = """
        namespace App.Api
        {
            [ApiController, Route("items")]
            public sealed class ItemsController : ControllerBase
            {
                [HttpPost("search")] public int Search() => 1;
                [HttpPost("search/{page}")] public int Search(int page) => 1;
                [HttpGet("list")] public int List() => 1;
                [HttpGet("accept")] public void Accept() { }
                [HttpPut("{id}")] public void Replace(int id) { }
            }

            [ApiController, Route("reports")]
            public sealed class ReportsController : ControllerBase
            {
                [HttpPost("preview")] public int PreviewTotals() => 1;
                [HttpPost("preview-lines")] public int PreviewLines() => 1;
                [HttpGet("preview-cached")] public int PreviewCached() => 1;
                [HttpPost("run")] public void Run() { }
            }
        }
        """;

    [Fact]
    public void A_Pattern_Classifies_Every_Overload_And_Globs_Reach_The_Method_Segment()
    {
        var result = Extract(Configured, """
            operations:
              queries:
                - App.Api.ItemsController.Search
                - App.Api.ReportsController.Preview*
              mutations:
                - App.Api.ItemsController.Accept
            """);

        var kinds = Kinds(result);
        var overloads = kinds.Where(k => k.Key.StartsWith("Items.Search", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, overloads.Count);
        Assert.All(overloads, k => Assert.Equal(OperationKind.Query, k.Value));
        Assert.Equal(OperationKind.Query, kinds["Reports.PreviewTotals"]);
        Assert.Equal(OperationKind.Query, kinds["Reports.PreviewLines"]);
        Assert.Equal(OperationKind.Mutation, kinds["Reports.Run"]);
        Assert.Equal(OperationKind.Mutation, kinds["Items.Accept"]);
        Assert.Equal(OperationKind.Query, kinds["Items.List"]);
    }

    [Fact]
    public void A_Wildcard_Pattern_That_Repeats_The_Method_For_Some_Actions_Is_One_Info()
    {
        var result = Extract(Configured, """
            operations:
              queries:
                - App.Api.ReportsController.Preview*
            """);

        var info = Assert.Single(Of(result, DiagnosticCatalog.OperationPatternPartlyRepeatsMethod));
        Assert.Equal("operations.queries[App.Api.ReportsController.Preview*]", info.Subject);
        Assert.Equal("1 of the 3 actions the pattern classifies is a query by its HTTP method already: App.Api.ReportsController.PreviewCached (GET).", info.Message);
        Assert.True(info.IsInfo);
        Assert.Empty(Of(result, DiagnosticCatalog.OperationPatternRepeatsMethod));
    }

    [Fact]
    public void A_Pattern_Without_A_Wildcard_That_Repeats_The_Method_Is_SW5005()
    {
        var result = Extract(Configured, """
            operations:
              queries:
                - App.Api.ItemsController.List
              mutations:
                - App.Api.ReportsController.Run
            """);

        Assert.Equal(
            [
                ("operations.mutations[App.Api.ReportsController.Run]", "has no effect: App.Api.ReportsController.Run (POST) is a mutation by its HTTP method already. Delete the entry."),
                ("operations.queries[App.Api.ItemsController.List]", "has no effect: App.Api.ItemsController.List (GET) is a query by its HTTP method already. Delete the entry."),
            ],
            Of(result, DiagnosticCatalog.OperationPatternRepeatsMethod).Select(d => (d.Subject, d.Message)).OrderBy(t => t.Subject, StringComparer.Ordinal));
        Assert.False(Of(result, DiagnosticCatalog.OperationPatternRepeatsMethod).First().IsInfo);
    }

    [Fact]
    public void A_Wildcard_Query_Pattern_On_Put_Warns_Per_Action()
    {
        var result = Extract(Configured, """
            operations:
              queries:
                - App.Api.ItemsController.*
            """);

        var warning = Assert.Single(Of(result, DiagnosticCatalog.QueryWithUnsafeMethod));
        Assert.Equal("Items.Replace", warning.Subject);
        Assert.StartsWith("the pattern 'App.Api.ItemsController.*' of operations.queries classifies a PUT action as a query", warning.Message);
        Assert.Equal(OperationKind.Query, Kinds(result)["Items.Replace"]);
    }

    [Fact]
    public void An_Action_Matched_By_Both_Lists_Fails_The_Extraction_Naming_Both_Patterns()
    {
        var error = Assert.Throws<ExtractionException>(() => Extract(Configured, """
            operations:
              queries:
                - App.Api.ReportsController.*
              mutations:
                - App.Api.**.Run
            """));

        Assert.Contains("App.Api.ReportsController.Run", error.Message);
        Assert.Contains("'App.Api.ReportsController.*' of operations.queries", error.Message);
        Assert.Contains("'App.Api.**.Run' of operations.mutations", error.Message);
    }

    [Fact]
    public void A_Pattern_That_Matches_No_Action_Is_SW5007_With_A_Suggestion()
    {
        var result = Extract(Configured, """
            operations:
              queries:
                - App.Api.ItemsController.Serach
                - App.Api.ItemsController
                - App.Api.*
            """);

        Assert.Equal(
            [
                ("operations.queries[App.Api.*]", null),
                ("operations.queries[App.Api.ItemsController.Serach]", "Did you mean 'App.Api.ItemsController.Search'?"),
                ("operations.queries[App.Api.ItemsController]", "Did you mean 'App.Api.ItemsController.*'?"),
            ],
            Of(result, DiagnosticCatalog.UnmatchedOperationPattern)
                .Select(d => (d.Subject, d.Message.Contains("Did you mean", StringComparison.Ordinal) ? d.Message[d.Message.IndexOf("Did you mean", StringComparison.Ordinal)..] : null))
                .OrderBy(t => t.Subject, StringComparer.Ordinal));
    }

    [Fact]
    public void An_Attribute_Wins_Over_A_Pattern_Which_Is_Then_SW5002()
    {
        var result = Extract("""
            namespace App.Api
            {
                [ApiController, Route("items")]
                public sealed class ItemsController : ControllerBase
                {
                    [HttpGet("accept"), ClientMutation] public void Accept() { }
                    [HttpPost("search"), ClientQuery] public int Search() => 1;
                }
            }
            """, """
            operations:
              queries:
                - App.Api.ItemsController.*
            """);

        Assert.Equal(OperationKind.Mutation, Kinds(result)["Items.Accept"]);
        var overruled = Assert.Single(Of(result, DiagnosticCatalog.IneffectiveConfigKey));
        Assert.Equal("operations.queries[App.Api.ItemsController.*]", overruled.Subject);
        Assert.StartsWith("has no effect where an attribute classifies the action otherwise, and the attribute wins over the config: [ClientMutation] on App.Api.ItemsController.Accept.", overruled.Message);
        // The pattern agrees with the attribute on Search and is not reported for it; nor is it
        // an info about the default: the only action it classifies is overruled.
        Assert.Empty(Of(result, DiagnosticCatalog.OperationPatternPartlyRepeatsMethod));
    }

    private const string Inherited = """
        namespace App.Api
        {
            public abstract class ListingController : ControllerBase
            {
                [HttpPost("search")] public int Search() => 1;
                [HttpPost("save")] public virtual void Save() { }
            }

            [ApiController, Route("items")]
            public sealed class ItemsController : ListingController
            {
                [ClientQuery] public override void Save() { }
            }

            [ApiController, Route("orders")]
            public sealed class OrdersController : ListingController { }
        }
        """;

    [Fact]
    public void An_Inherited_Action_Is_Named_By_The_Controller_It_Is_Served_Under()
    {
        var result = Extract(Inherited, """
            operations:
              queries:
                - App.Api.ItemsController.Search
            """);

        var kinds = Kinds(result);
        Assert.Equal(OperationKind.Query, kinds["Items.Search"]);
        Assert.Equal(OperationKind.Mutation, kinds["Orders.Search"]);
        // The override carries its own attribute; the base method's is not looked at.
        Assert.Equal(OperationKind.Query, kinds["Items.Save"]);
        Assert.Equal(OperationKind.Mutation, kinds["Orders.Save"]);
        Assert.Empty(Of(result, DiagnosticCatalog.UnmatchedOperationPattern));
    }

    [Fact]
    public void A_Pattern_Naming_The_Base_Class_Matches_No_Action()
    {
        var result = Extract(Inherited, """
            operations:
              queries:
                - App.Api.ListingController.Search
            """);

        Assert.Single(Of(result, DiagnosticCatalog.UnmatchedOperationPattern));
        Assert.Equal(OperationKind.Mutation, Kinds(result)["Items.Search"]);
    }

    [Fact]
    public void The_Attributes_Elsewhere_Are_SW4005()
    {
        var result = Extract("""
            namespace App.Api
            {
                public interface IFeed { Task Changed(int id); }

                public sealed class FeedHub : Hub<IFeed>
                {
                    [ClientQuery] public Task<int> Count() => Task.FromResult(1);
                }

                public abstract class BaseController : ControllerBase
                {
                    [HttpPost("save"), ClientQuery] public virtual int Save() => 1;
                }

                [ApiController, Route("items")]
                public sealed class ItemsController : BaseController
                {
                    public override int Save() => 2;
                }
            }
            """);

        Assert.Equal(
            ["App.Api.BaseController.Save", "App.Api.FeedHub.Count"],
            Of(result, DiagnosticCatalog.AttributeWithoutEffect).Select(d => d.Subject).Order(StringComparer.Ordinal));
        Assert.Equal(OperationKind.Mutation, Kinds(result)["Items.Save"]);
    }

    [Fact]
    public void An_Excluded_Action_Is_Classified_And_Reported_All_The_Same()
    {
        var result = Extract("""
            namespace App.Api
            {
                [ApiController, Route("items")]
                public sealed class ItemsController : ControllerBase
                {
                    [HttpGet, ClientExclude] public int List() => 1;
                    [HttpGet("one")] public int One() => 1;
                }
            }
            """, """
            operations:
              mutations:
                - App.Api.ItemsController.List
            """);

        Assert.Empty(Of(result, DiagnosticCatalog.UnmatchedOperationPattern));
        Assert.DoesNotContain("Items.List", Kinds(result).Keys);
    }

    [Fact]
    public void The_Explanation_Says_How_Each_Action_Is_Classified_And_Why()
    {
        var result = Extract(Configured.Replace("[HttpGet(\"accept\")]", "[HttpGet(\"accept\"), ClientMutation]", StringComparison.Ordinal), """
            operations:
              queries:
                - App.Api.ItemsController.Search
            """, explain: true);

        ExplainedOperation Of(string symbol) => Assert.Single(Assert.Single(result.Explanation!.Symbols, s => s.Symbol == symbol).Operations!);

        var list = Of("App.Api.ItemsController.List");
        Assert.Equal(("query", "GET", "Default"), (list.Kind, list.Method, list.Rule));
        Assert.Equal("GET is a safe HTTP method, so the action is a query by default.", list.Because);

        var accept = Of("App.Api.ItemsController.Accept");
        Assert.Equal(("mutation", "Attribute:ClientMutation", "Backend.cs:13"), (accept.Kind, accept.Rule, accept.Location));
        Assert.Equal("[ClientMutation] at Backend.cs:13 makes it a mutation, whatever its HTTP method (GET) and the operations patterns say.", accept.Because);

        // Two overloads, one entry each.
        var search = result.Explanation!.Symbols.Where(s => s.Symbol == "App.Api.ItemsController.Search").ToList();
        Assert.Equal(2, search.Count);
        Assert.All(search, s => Assert.Equal(("query", "Config:Queries", "App.Api.ItemsController.Search"), (s.Operations![0].Kind, s.Operations[0].Rule, s.Operations[0].Pattern)));
        Assert.Equal("The pattern 'App.Api.ItemsController.Search' of operations.queries makes it a query (it is a mutation by its HTTP method, POST).", search[0].Operations![0].Because);

        Assert.Null(Assert.Single(result.Explanation!.Symbols, s => s.Symbol == "App.Api.ItemsController").Operations);
    }

    [Fact]
    public void The_Explanation_Names_The_Controller_Of_An_Inherited_Action()
    {
        var result = Extract(Inherited, """
            operations:
              queries:
                - App.Api.ItemsController.Search
            """, explain: true);

        var search = Assert.Single(result.Explanation!.Symbols, s => s.Symbol == "App.Api.ListingController.Search");
        Assert.Equal(
            [("App.Api.ItemsController", "query"), ("App.Api.OrdersController", "mutation")],
            search.Operations!.Select(o => (o.Controller, o.Kind)));
    }

    [Fact]
    public void The_Generation_Path_Has_The_Same_Model_And_Warnings_As_The_Explaining_One()
    {
        const string yaml = """
            operations:
              queries:
                - App.Api.ItemsController.Search
            """;
        var plain = Extract(Configured, yaml);
        var explained = Extract(Configured, yaml, explain: true);

        Assert.Equal(plain.Diagnostics, explained.Diagnostics);
        Assert.Equal(Kinds(plain), Kinds(explained));
    }

    [Fact]
    public void The_Subject_Of_An_Attribute_Diagnostic_Is_The_Operation_Label_Of_The_Target()
    {
        // Two controllers of one class name, one renamed for the client: two operations, two subjects.
        var result = Extract("""
            namespace App.A
            {
                [ApiController, Route("a")]
                public sealed class DupController : ControllerBase
                {
                    [HttpGet, ClientQuery] public int Get() => 1;
                    [HttpPut("{id}"), ClientQuery] public int Put(int id) => 1;
                }
            }

            namespace App.B
            {
                [ApiController, Route("b"), ClientRename("Dup2")]
                public sealed class DupController : ControllerBase
                {
                    [HttpGet, ClientQuery] public int Get() => 1;
                    [HttpPut("{id}"), ClientQuery] public int Put(int id) => 1;
                }
            }
            """);

        Assert.Equal(["Dup.Get", "Dup2.Get"], Of(result, DiagnosticCatalog.ClassificationRepeatsMethod).Select(d => d.Subject).Order(StringComparer.Ordinal));
        Assert.Equal(["Dup.Put", "Dup2.Put"], Of(result, DiagnosticCatalog.QueryWithUnsafeMethod).Select(d => d.Subject).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_Pattern_Without_A_Wildcard_Whose_Overloads_Repeat_The_Method_Only_Partly_Is_An_Info()
    {
        var result = Extract("""
            namespace App.Api
            {
                [ApiController, Route("items")]
                public sealed class ItemsController : ControllerBase
                {
                    [HttpPost("search")] public int Search() => 1;
                    [HttpGet("search/{page}")] public int Search(int page) => 1;
                }
            }
            """, """
            operations:
              queries:
                - App.Api.ItemsController.Search
            """);

        Assert.Empty(Of(result, DiagnosticCatalog.OperationPatternRepeatsMethod));
        var info = Assert.Single(Of(result, DiagnosticCatalog.OperationPatternPartlyRepeatsMethod));
        Assert.Equal("1 of the 2 actions the pattern classifies is a query by its HTTP method already: App.Api.ItemsController.Search (GET).", info.Message);
    }

    [Fact]
    public void An_Action_With_Several_Methods_Is_Classified_By_The_Method_Of_Its_First_Route()
    {
        // One operation per action, for its first route (SW2014): that route's method is classified.
        var result = Extract("""
            namespace App.Api
            {
                [ApiController, Route("items")]
                public sealed class ItemsController : ControllerBase
                {
                    [AcceptVerbs("POST", "GET", Route = "a")] public int PostFirst() => 1;
                    [AcceptVerbs("GET", "POST", Route = "b")] public int GetFirst() => 1;
                    [HttpPost("c"), HttpGet("c"), ClientMutation] public int PostThenGet() => 1;
                    [HttpGet("d"), HttpPost("d"), ClientQuery] public int GetThenPost() => 1;
                }
            }
            """, """
            operations:
              queries:
                - App.Api.ItemsController.PostFirst
                - App.Api.ItemsController.GetFirst
            """);

        var operations = result.Model.Rest.Single().Operations.ToDictionary(o => o.Name);
        Assert.Equal(4, operations.Count);
        Assert.Equal((RestMethod.Post, OperationKind.Query), (operations["PostFirst"].Method, operations["PostFirst"].Kind));
        Assert.Equal((RestMethod.Get, OperationKind.Query), (operations["GetFirst"].Method, operations["GetFirst"].Kind));
        Assert.Equal((RestMethod.Post, OperationKind.Mutation), (operations["PostThenGet"].Method, operations["PostThenGet"].Kind));
        Assert.Equal((RestMethod.Get, OperationKind.Query), (operations["GetThenPost"].Method, operations["GetThenPost"].Kind));
        Assert.Equal(4, Of(result, DiagnosticCatalog.FurtherRoutes).Count());

        // The pattern on GetFirst repeats its GET; the one on PostFirst does not.
        Assert.Equal(["operations.queries[App.Api.ItemsController.GetFirst]"], Of(result, DiagnosticCatalog.OperationPatternRepeatsMethod).Select(d => d.Subject));
        Assert.Equal(["Items.GetThenPost", "Items.PostThenGet"], Of(result, DiagnosticCatalog.ClassificationRepeatsMethod).Select(d => d.Subject).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void An_Attribute_On_An_Overridden_Action_Does_Not_Reach_The_Override_And_Says_So()
    {
        var result = Extract("""
            namespace App.Api
            {
                public abstract class CrudController<T> : ControllerBase
                {
                    [HttpPost("ovr"), ClientQuery] public virtual int Ovr() => 1;
                }

                [ApiController, Route("a")]
                public sealed class AController : CrudController<int>
                {
                    public override int Ovr() => 2;
                }

                [ApiController, Route("b")]
                public sealed class BController : CrudController<int> { }
            }
            """);

        var kinds = Kinds(result);
        Assert.Equal(OperationKind.Mutation, kinds["A.Ovr"]);
        Assert.Equal(OperationKind.Query, kinds["B.Ovr"]);
        var warning = Assert.Single(Of(result, DiagnosticCatalog.AttributeWithoutEffect));
        Assert.Equal("App.Api.CrudController<T>.Ovr", warning.Subject);
        Assert.Contains("does not reach its override in App.Api.AController", warning.Message);
    }

    [Fact]
    public void A_Pattern_The_Attribute_Already_Says_Is_SW5002()
    {
        var result = Extract("""
            namespace App.Api
            {
                [ApiController, Route("items")]
                public sealed class ItemsController : ControllerBase
                {
                    [HttpPost("same"), ClientQuery] public int Same() => 1;
                }
            }
            """, """
            operations:
              queries:
                - App.Api.ItemsController.Same
            """);

        var warning = Assert.Single(Of(result, DiagnosticCatalog.IneffectiveConfigKey));
        Assert.Equal("operations.queries[App.Api.ItemsController.Same]", warning.Subject);
        Assert.Equal(
            "has no effect: [ClientQuery] on App.Api.ItemsController.Same already says so, and the attribute wins over the config. Delete the entry.",
            warning.Message);
    }

    [Fact]
    public void A_Method_That_Is_No_Operation_Is_Neither_Matched_Nor_Classified()
    {
        var result = Extract("""
            namespace App.Api
            {
                [ApiController, Route("items")]
                public sealed class ItemsController : ControllerBase
                {
                    [Route("plain")] public int Plain() => 1;
                    [HttpGet] public int List() => 1;
                }

                public sealed class LegacyController : ControllerBase
                {
                    [HttpPost, ClientQuery] public int Conventional() => 1;
                }
            }
            """, """
            operations:
              queries:
                - App.Api.ItemsController.Plain
            """);

        var unmatched = Assert.Single(Of(result, DiagnosticCatalog.UnmatchedOperationPattern));
        Assert.Equal("operations.queries[App.Api.ItemsController.Plain]", unmatched.Subject);
        Assert.Contains("App.Api.ItemsController.Plain is no operation", unmatched.Message);
        var misplaced = Assert.Single(Of(result, DiagnosticCatalog.AttributeWithoutEffect));
        Assert.Equal("App.Api.LegacyController.Conventional", misplaced.Subject);
    }

    [Fact]
    public Task The_Classification_Of_Every_Rule_Matches_Its_Snapshot()
    {
        // One action per rule; every kind is written out (a model snapshot leaves out the default, Query).
        var result = Extract("""
            namespace App.Api
            {
                [ApiController, Route("items")]
                public sealed class ItemsController : ControllerBase
                {
                    [HttpGet] public int List() => 1;
                    [HttpHead("head")] public void Head() { }
                    [HttpOptions("options")] public void Options() { }
                    [HttpPost] public void Create() { }
                    [HttpPut("{id}")] public void Replace(int id) { }
                    [HttpPatch("{id}")] public void Update(int id) { }
                    [HttpDelete("{id}")] public void Remove(int id) { }
                    [HttpPost("search"), ClientQuery] public int Search() => 1;
                    [HttpGet("accept"), ClientMutation] public void Accept() { }
                    [HttpPost("preview")] public int Preview() => 1;
                    [HttpGet("confirm")] public void Confirm() { }
                    [HttpPost("calc"), ClientQuery] public int Calculate() => 1;
                }
            }
            """, """
            operations:
              queries:
                - App.Api.ItemsController.Preview
              mutations:
                - App.Api.ItemsController.Confirm
                - App.Api.ItemsController.Calculate
            """);

        var lines = result.Model.Rest
            .SelectMany(r => r.Operations.Select(o => $"{r.Name}.{o.Name} {o.Method.ToString().ToUpperInvariant()} {o.Kind}"))
            .Order(StringComparer.Ordinal);
        return SignWeave.Tests.Shared.Snapshots.MatchTextAsync("OperationKinds", "classification", string.Join("\n", lines) + "\n");
    }
}
