using SignWeave.Config;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #57, ADR 0001: the route tokens <c>[controller]</c>, <c>[action]</c> and <c>[area]</c> are
/// replaced as MVC replaces them. What the framework serves for each template is pinned by
/// <c>RouteTokenRoundTripTests</c> in the .NET generator's tests.
/// </summary>
public sealed class RouteTokenTests
{
    private static ExtractionResult ExtractResult(string source, RouteOptions? options = null)
    {
        var compilation = CompilationFixture.Build("using System.Threading.Tasks;\nusing Microsoft.AspNetCore.Mvc;\nnamespace Test;\n" + source);
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));

        return SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Test",
            Target = "typescript",
            Config = options is null ? null : new SignWeaveConfig { RouteOptions = options },
        });
    }

    /// <summary><c>Name: prefix|path</c> of every operation of the one controller.</summary>
    private static string[] Paths(string source, RouteOptions? options = null)
    {
        var resource = ExtractResult(source, options).Model.Rest.Single();
        return resource.Operations.Select(o => $"{o.Name}: {resource.RoutePrefix}|{o.Path}").ToArray();
    }

    private const string Reports = """
        [ApiController, Route("api/[controller]/[action]")]
        public class ReportsController : ControllerBase
        {
            [HttpGet] public int Daily() => 1;
            [HttpGet("{id}")] public int Weekly(int id) => 1;
            [HttpGet] public Task<int> MonthlyAsync() => Task.FromResult(1);
            [HttpGet, ActionName("yearly")] public int Annual() => 1;
            [HttpGet, ActionName("NamedAsync")] public int Named() => 1;
            [HttpGet("/abs/[controller]/[action]")] public int Absolute() => 1;
        }
        """;

    [Fact]
    public void An_Action_Token_In_The_Controllers_Route_Makes_Every_Path_The_Operations_Own()
        // The prefix differs per action, so the resource has none and each path is absolute.
        => Assert.Equal(
            [
                "Absolute: |/abs/Reports/Absolute",
                // [ActionName] names the action.
                "Annual: |/api/Reports/yearly",
                "Daily: |/api/Reports/Daily",
                // A trailing "Async" is not part of the action's name.
                "MonthlyAsync: |/api/Reports/Monthly",
                // A name from [ActionName] is taken as it is.
                "Named: |/api/Reports/NamedAsync",
                "Weekly: |/api/Reports/Weekly/{id}",
            ],
            Paths(Reports));

    [Fact]
    public void The_Async_Suffix_Stays_Where_The_Backend_Keeps_It()
    {
        var paths = Paths(Reports, new RouteOptions { SuppressAsyncSuffixInActionNames = false });

        Assert.Contains("MonthlyAsync: |/api/Reports/MonthlyAsync", paths);
        Assert.Contains("Named: |/api/Reports/NamedAsync", paths);
    }

    private const string Users = """
        [ApiController, Area("admin"), Route("[area]/[controller]")]
        public class UsersController : ControllerBase
        {
            [HttpGet] public int List() => 1;
            [HttpGet("[action]/{id}")] public int Details(int id) => 1;
            [HttpGet("[[x]]/[Action]")] public int Lit() => 1;
            [HttpGet("over"), Area("other")] public int Over() => 1;
        }
        """;

    [Fact]
    public void Area_And_Action_Tokens_Are_Replaced_In_The_Prefix_And_In_The_Actions_Template()
        => Assert.Equal(
            [
                "Details: admin/Users|Details/{id}",
                "List: admin/Users|",
                // "[[" and "]]" are literal brackets, and a token's name is matched without regard to case.
                "Lit: admin/Users|[x]/Lit",
                // An [Area] on the action wins over the controller's: another prefix, so its own path.
                "Over: admin/Users|/other/Users/over",
            ],
            Paths(Users));

    [Fact]
    public void LowercaseUrls_Applies_To_What_A_Token_Is_Replaced_With()
    {
        var options = new RouteOptions { LowercaseUrls = true };

        Assert.Equal(
            ["Details: admin/users|details/{id}", "List: admin/users|", "Lit: admin/users|[x]/lit", "Over: admin/users|/other/users/over"],
            Paths(Users, options));
        Assert.Contains("Weekly: |/api/reports/weekly/{id}", Paths(Reports, options));
    }

    [Theory]
    [InlineData("api/[Controller]", "api/Tags")]
    [InlineData("api/[CONTROLLER]/x", "api/Tags/x")]
    public void A_Token_Is_Matched_Whatever_Its_Case(string route, string prefix)
        => Assert.Equal(
            [$"All: {prefix}|"],
            Paths($$"""
                [ApiController, Route("{{route}}")]
                public class TagsController : ControllerBase
                {
                    [HttpGet] public int All() => 1;
                }
                """));

    [Fact]
    public void Tokens_In_A_Route_Attribute_On_The_Action_Are_Replaced_Too()
    {
        // #227: [Route] gives the action's template. The routes the client does not call are
        // named with their tokens replaced as well.
        var result = ExtractResult("""
            [ApiController, Route("api/[controller]")]
            public class TagsController : ControllerBase
            {
                [HttpGet, Route("[action]/all"), Route("every/[action]")] public int List() => 1;
            }
            """);

        var resource = result.Model.Rest.Single();
        Assert.Equal(["List: api/Tags|List/all"], resource.Operations.Select(o => $"{o.Name}: {resource.RoutePrefix}|{o.Path}"));
        Assert.Equal(
            "The action has 2 routes. The client method is for the first, GET /api/Tags/List/all; it does not call GET /api/Tags/every/List.",
            Assert.Single(result.Diagnostics, d => d.Code == "SW2014").Message);
    }

    [Fact]
    public void The_Controller_Token_Is_The_Class_Name_Without_Its_Suffix_In_Any_Case()
        => Assert.Equal(
            ["All: api/lower|"],
            Paths("""
                [ApiController, Route("api/[controller]")]
                public class lowerCONTROLLER : ControllerBase
                {
                    [HttpGet] public int All() => 1;
                }
                """));

    [Fact]
    public void An_Area_On_A_Base_Class_And_An_Inherited_Action_Name_Count()
        => Assert.Equal(
            ["Find: adm/Items|lookup"],
            Paths("""
                [Area("adm")]
                public abstract class AreaController : ControllerBase
                {
                    [HttpGet("[action]"), ActionName("lookup")] public virtual int Find() => 1;
                }
                [ApiController, Route("[area]/[controller]")]
                public class ItemsController : AreaController
                {
                    public override int Find() => 2;
                }
                """));

    [Fact]
    public void A_Doubled_Bracket_In_A_Constraint_Is_One_Bracket()
        => Assert.Equal(
            ["Re: api|re/{id:regex(^[a-c]+$)}"],
            Paths("""
                [ApiController, Route("api")]
                public class TagsController : ControllerBase
                {
                    [HttpGet("re/{id:regex(^[[a-c]]+$)}")] public int Re(string id) => 1;
                }
                """));

    [Theory]
    [InlineData("[area]/[controller]", "", "The route '[area]/Users' has the token [area], whose value is not known")]
    [InlineData("api", "[module]/x", "The route 'api/[module]/x' has the token [module], whose value is not known")]
    [InlineData("api", "/[area]/[zone]", "The route '/[area]/[zone]' has the token [area], [zone], whose value is not known")]
    public void An_Action_With_A_Token_Without_A_Value_Is_Left_Out_And_Reported(string route, string template, string message)
    {
        var result = ExtractResult($$"""
            [ApiController, Route("{{route}}")]
            public class UsersController : ControllerBase
            {
                [HttpGet("{{template}}")] public int List() => 1;
            }
            """);

        Assert.Empty(result.Model.Rest);
        var warning = Assert.Single(result.Diagnostics, d => d.Code == "SW2011");
        Assert.Equal("Users.List", warning.Subject);
        Assert.StartsWith(message + ", so the action is left out of the client.", warning.Message);
    }
}
