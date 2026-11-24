using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #58, ADR 0028: overloaded actions. Each overload MVC can route gets an operation with a name
/// of its own; overloads it cannot tell apart get none. What the framework does with each case
/// is pinned by <c>OverloadedActionRoundTripTests</c> in the .NET generator's tests.
/// </summary>
public sealed class OverloadedActionTests
{
    private static ExtractionResult ExtractResult(string actions, string target = "typescript")
    {
        // Attributes the extractor does not know: an action constraint, and one of a versioning namespace.
        const string Attributes = """
            namespace Test
            {
                public sealed class OnlyInternalAttribute : System.Attribute, Microsoft.AspNetCore.Mvc.ActionConstraints.IActionConstraintMetadata
                {
                }
            }

            namespace Sample.Versioning
            {
                public sealed class MapToVersionAttribute(string version) : System.Attribute
                {
                    public string Version => version;
                }
            }
            """;
        var compilation = CompilationFixture.Build([Attributes, $$"""
            using System.Threading;
            using Microsoft.AspNetCore.Mvc;
            using SignWeave;
            namespace Test;
            public record Item(int Id);
            [ApiController, Route("api/items")]
            public class ItemsController : ControllerBase
            {
                {{actions}}
            }
            """]);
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

    /// <summary><c>Name: VERB path</c> of every operation.</summary>
    private static string[] Operations(string actions)
        => ExtractResult(actions).Model.Rest.SelectMany(r => r.Operations)
            .Select(o => $"{o.Name}: {o.Method.ToString().ToUpperInvariant()} {o.Path}").ToArray();

    [Fact]
    public void An_Action_That_Is_The_Only_One_With_Its_Name_Keeps_It()
        => Assert.Equal(
            ["Get: GET {id}", "List: GET "],
            Operations("""
                [HttpGet] public int List() => 1;
                [HttpGet("{id}")] public int Get(int id) => 1;
                """));

    [Theory]
    // The last literal segment that not all of them have.
    [InlineData("""
        [HttpGet("fast")] public int Query(string q) => 1;
        [HttpGet("slow")] public int Query(string q, CancellationToken ct) => 1;
        """, "QueryFast: GET fast", "QuerySlow: GET slow")]
    [InlineData("""
        [HttpGet("search")] public int Search() => 1;
        [HttpGet("search/advanced/{id}")] public int Search(int id) => 1;
        """, "Search: GET search", "SearchAdvanced: GET search/advanced/{id}")]
    // A segment that starts with the method's name is the name already.
    [InlineData("""
        [HttpGet("export")] public int Export() => 1;
        [HttpGet("export-csv")] public int Export(int id) => 1;
        """, "Export: GET export", "ExportCsv: GET export-csv")]
    // The HTTP method.
    [InlineData("""
        [HttpPut("{id}")] public void Update(int id, Item body) { }
        [HttpPatch("{id}")] public void Update(int id, Item body, bool dryRun) { }
        """, "UpdatePatch: PATCH {id}", "UpdatePut: PUT {id}")]
    // The placeholders that not all of them have; the route without any keeps the name.
    [InlineData("""
        [HttpGet] public int Get() => 1;
        [HttpGet("{id}")] public int Get(int id) => 1;
        """, "Get: GET ", "GetById: GET {id}")]
    [InlineData("""
        [HttpGet("{id}")] public int Get(int id) => 1;
        [HttpGet("{id}/{version}")] public int Get(int id, int version) => 1;
        [HttpGet("{id}/{version}/{part}")] public int Get(int id, int version, int part) => 1;
        """, "Get: GET {id}", "GetByVersion: GET {id}/{version}", "GetByVersionAndPart: GET {id}/{version}/{part}")]
    // The segment and the placeholders together.
    [InlineData("""
        [HttpGet] public int Get() => 1;
        [HttpGet("{id}")] public int Get(int id) => 1;
        [HttpGet("{id}/details")] public int Get(int id, bool full) => 1;
        """, "Get: GET ", "GetById: GET {id}", "GetDetailsById: GET {id}/details")]
    // And with the HTTP method.
    [InlineData("""
        [HttpGet("{id}")] public int Do(int id) => 1;
        [HttpPost("{id}")] public int Do(int id, Item body) => 1;
        [HttpPost("{id}/now")] public int Do(int id, bool now) => 1;
        """, "DoGet: GET {id}", "DoPost: POST {id}", "DoPostNow: POST {id}/now")]
    // Nothing of the routes' names tells them apart: numbered in the order of the routes.
    [InlineData("""
        [HttpGet("{id:int}")] public int Find(int id) => 1;
        [HttpGet("{id:alpha}")] public int Find(string id) => 1;
        """, "Find1: GET {id:alpha}", "Find2: GET {id:int}")]
    public void Overloads_Are_Named_By_What_Distinguishes_Their_Routes(string actions, params string[] expected)
        => Assert.Equal(expected, Operations(actions));

    [Fact]
    public void The_Names_Do_Not_Depend_On_The_Order_Of_The_Declarations()
    {
        const string First = """[HttpGet("{id:int}")] public int Find(int id) => 1;""";
        const string Second = """[HttpGet("{id:alpha}")] public int Find(string id) => 1;""";
        const string Third = """[HttpGet] public int Find() => 1;""";

        var expected = Operations(First + Second + Third);
        Assert.Equal(expected, Operations(Third + Second + First));
        Assert.Equal(expected, Operations(Second + First + Third));
    }

    [Fact]
    public void ClientRename_On_An_Action_Names_The_Operation()
        => Assert.Equal(
            ["Fetch: GET {id}", "List: GET "],
            Operations("""
                [HttpGet] public int List() => 1;
                [HttpGet("{id}"), ClientRename("Fetch")] public int Get(int id) => 1;
                """));

    [Fact]
    public void A_Renamed_Overload_Is_No_Overload_Of_That_Name_Any_More()
    {
        // One left with the name: it keeps it.
        Assert.Equal(
            ["Get: GET ", "One: GET {id}"],
            Operations("""
                [HttpGet] public int Get() => 1;
                [HttpGet("{id}"), ClientRename("One")] public int Get(int id) => 1;
                """));

        // Two left: named by their routes, and the renamed one as it says.
        Assert.Equal(
            ["Get: GET ", "GetById: GET {id}", "Newest: GET newest"],
            Operations("""
                [HttpGet] public int Get() => 1;
                [HttpGet("{id}")] public int Get(int id) => 1;
                [HttpGet("newest"), ClientRename("Newest")] public int Get(bool newest) => 1;
                """));
    }

    [Fact]
    public void A_Rename_Applies_To_The_Targets_It_Names()
    {
        const string Actions = """
            [HttpGet] public int Get() => 1;
            [HttpGet("{id}"), ClientRename("One", Targets = new[] { "dotnet" })] public int Get(int id) => 1;
            """;

        Assert.Equal(["Get", "One"], ExtractResult(Actions, "dotnet").Model.Rest.Single().Operations.Select(o => o.Name));
        Assert.Equal(["Get", "GetById"], ExtractResult(Actions, "typescript").Model.Rest.Single().Operations.Select(o => o.Name));
    }

    [Fact]
    public void A_Rename_To_The_Name_Of_Another_Operation_Fails_The_Extraction()
    {
        var ex = Assert.Throws<ExtractionException>(() => ExtractResult("""
            [HttpGet] public int List() => 1;
            [HttpGet("{id}"), ClientRename("List")] public int Get(int id) => 1;
            """));

        Assert.Equal(
            "Operation name collision for target 'typescript': the actions of 'Test.ItemsController' for 'GET api/items' and 'GET api/items/{id}' "
            + "would both be emitted as 'list'. Give one of them another name with [ClientRename(\"…\")] (optionally scoped with Targets = …).",
            ex.Message);
    }

    [Theory]
    // The same template.
    [InlineData("""
        [HttpGet("same")] public int Same() => 1;
        [HttpGet("same")] public int Same(int x) => 1;
        """, "Same() and Same(int)", "GET /api/items/same")]
    // Templates that differ in case, or in the name of a placeholder, match the same paths.
    [InlineData("""
        [HttpGet("by/{id}")] public int By(int id) => 1;
        [HttpGet("BY/{name}")] public int By(string name) => 1;
        """, "By(int) and By(string)", "GET /api/items/by/{id}")]
    // Not only overloads: any two actions.
    [InlineData("""
        [HttpGet("x")] public int One() => 1;
        [HttpGet("x")] public int Two() => 1;
        """, "One() and Two()", "GET /api/items/x")]
    public void Actions_MVC_Cannot_Tell_Apart_Are_Left_Out_And_Reported(string actions, string methods, string route)
    {
        var result = ExtractResult("[HttpGet] public int List() => 1;\n" + actions);

        Assert.Equal(["List"], result.Model.Rest.Single().Operations.Select(o => o.Name));
        var warning = Assert.Single(result.Diagnostics, d => d.Code == "SW2010");
        Assert.StartsWith("Items.", warning.Subject);
        Assert.Equal(
            $"The actions {methods} all answer {route}. ASP.NET Core cannot tell them apart and fails every request for that route with an ambiguous match, "
            + "so none of them is a method of the client. Give them different routes or HTTP methods.",
            warning.Message);
    }

    [Fact]
    public void An_Action_That_Is_Left_Out_Reports_Nothing_Else()
    {
        // IActionResult without an annotation is SW2006 for an operation; these are none.
        var result = ExtractResult("""
            [HttpGet("same")] public IActionResult Same() => Ok();
            [HttpGet("same")] public IActionResult Same(int x) => Ok();
            """);

        Assert.Equal(["SW2010"], result.Diagnostics.Select(d => d.Code).Where(code => code.StartsWith("SW2", StringComparison.Ordinal)));
    }

    [Theory]
    // Another HTTP method, a constraint, an optional marker: other routes.
    [InlineData("""
        [HttpGet("x")] public int A() => 1;
        [HttpPost("x")] public int B() => 1;
        """)]
    [InlineData("""
        [HttpGet("{id:int}")] public int A(int id) => 1;
        [HttpGet("{id:alpha}")] public int B(string id) => 1;
        """)]
    [InlineData("""
        [HttpGet("x/{id}")] public int A(int id) => 1;
        [HttpGet("x/{id?}")] public int B(int? id = null) => 1;
        """)]
    public void Actions_MVC_Can_Tell_Apart_Stay(string actions)
    {
        var result = ExtractResult(actions);

        Assert.Equal(["A", "B"], result.Model.Rest.Single().Operations.Select(o => o.Name));
        Assert.DoesNotContain(result.Diagnostics, d => d.Code is "SW2010" or "SW2017" or "SW2018");
    }

    private static string[] Warnings(ExtractionResult result)
        => result.Diagnostics.Where(d => d.Code is "SW2010" or "SW2016" or "SW2017" or "SW2018").Select(d => $"{d.Code} {d.Subject}: {d.Message}").ToArray();

    [Fact]
    public void Of_Actions_Consumes_Tells_Apart_The_Client_Has_The_One_That_Takes_What_It_Sends()
    {
        // The client sends JSON; the overload for text/plain cannot be reached with that.
        var result = ExtractResult("""
            [HttpPost("x"), Consumes("application/json")] public int Save(Item item) => 1;
            [HttpPost("x"), Consumes("text/plain")] public int Save() => 1;
            """);

        var operation = Assert.Single(result.Model.Rest.Single().Operations);
        Assert.Equal("Save", operation.Name);
        Assert.NotNull(operation.Body);
        Assert.Equal(
            [
                "SW2018 Items.Save: Save() answers POST /api/items/x for a request with the content type text/plain ([Consumes]). "
                + "The client sends JSON, which another action of that route takes (Save(Item)), so the action cannot be reached and is left out of the client. "
                + "Give it a route of its own.",
            ],
            Warnings(result));
    }

    [Theory]
    // An action without [Consumes] takes what none of the others names.
    [InlineData("""
        [HttpPost("x"), Consumes("text/plain")] public int A() => 1;
        [HttpPost("x")] public int B(Item item) => 1;
        """, "B", "SW2018")]
    // A JSON type with a suffix is JSON.
    [InlineData("""
        [HttpPost("x"), Consumes("application/merge-patch+json")] public int A(Item item) => 1;
        [HttpPost("x"), Consumes("application/xml")] public int B(Item item) => 1;
        """, "A", "SW2018")]
    // None of them takes what the client sends.
    [InlineData("""
        [HttpPost("x"), Consumes("text/plain")] public int A() => 1;
        [HttpPost("x"), Consumes("application/xml")] public int B() => 1;
        """, "", "SW2018", "SW2018")]
    // Two that take JSON are still ambiguous.
    [InlineData("""
        [HttpPost("x"), Consumes("application/json")] public int A(Item item) => 1;
        [HttpPost("x"), Consumes("application/json", "text/json")] public int B(Item item) => 1;
        [HttpPost("x"), Consumes("text/plain")] public int C() => 1;
        """, "", "SW2018", "SW2010")]
    public void Consumes_Decides_Which_Action_Of_A_Route_A_Client_Reaches(string actions, string operations, params string[] codes)
    {
        var result = ExtractResult(actions);

        Assert.Equal(operations, string.Join(",", result.Model.Rest.SelectMany(r => r.Operations).Select(o => o.Name)));
        Assert.Equal(codes, Warnings(result).Select(w => w[..6]));
    }

    [Fact]
    public void Consumes_On_An_Action_That_Shares_Its_Route_With_None_Changes_Nothing()
    {
        var result = ExtractResult("""[HttpPost("x"), Consumes("text/plain")] public int A() => 1;""");

        Assert.Equal(["A"], result.Model.Rest.Single().Operations.Select(o => o.Name));
        Assert.Empty(Warnings(result));
    }

    [Theory]
    // An action constraint of the backend's own.
    [InlineData("[HttpGet(\"x\"), OnlyInternal] public int A() => 1;\n[HttpGet(\"x\")] public int B() => 1;")]
    // An attribute of a versioning namespace, on either of them.
    [InlineData("[HttpGet(\"x\")] public int A() => 1;\n[HttpGet(\"x\"), Sample.Versioning.MapToVersion(\"2\")] public int B() => 1;")]
    // An attribute of a routing namespace.
    [InlineData("[HttpGet(\"x\"), Microsoft.AspNetCore.Routing.Host(\"a.example\")] public int A() => 1;\n[HttpGet(\"x\")] public int B() => 1;")]
    public void Actions_Something_Unread_May_Tell_Apart_Are_Not_Called_Ambiguous(string actions)
    {
        var result = ExtractResult("[HttpGet] public int List() => 1;\n" + actions);

        // The first of them is the client's.
        Assert.Equal(["A", "List"], result.Model.Rest.Single().Operations.Select(o => o.Name));
        Assert.Equal(
            [
                "SW2017 Items.A: The actions A() and B() all answer GET /api/items/x, and an attribute on one of them may tell them apart in a way that is not read "
                + "(an action constraint, or an endpoint policy such as an API version). The client has a method for the first, A(), and none for the others. "
                + "Give them different routes, or leave out with [ClientExclude] the ones a client is not to call.",
            ],
            Warnings(result));
    }

    [Fact]
    public void A_Name_The_Routes_Give_That_Another_Action_Has_Is_Not_Worked_Around()
    {
        // "GetById" is what the placeholders name the second overload. Another suffix would give
        // the overloads names, and hand "getById" to the new action without a word.
        var result = ExtractResult("""
            [HttpGet] public int Get() => 1;
            [HttpGet("{id}")] public int Get(int id) => 1;
            [HttpGet("by/{id}")] public int GetById(int id) => 1;
            """);

        Assert.Equal(["Get1", "Get2", "GetById"], result.Model.Rest.Single().Operations.Select(o => o.Name));
        Assert.Equal(
            [
                "SW2016 Items.Get: The overloads of Get are named by what distinguishes their routes, but 'GetById' is the name of another action of the controller. "
                + "They are numbered instead: GET /api/items is Get1, GET /api/items/{id} is Get2. "
                + "A name can change when routes or actions are added; [ClientRename(\"…\")] on an action pins it.",
            ],
            Warnings(result));
    }

    [Fact]
    public void Overloads_Numbered_For_Want_Of_A_Difference_Are_Not_Reported()
    {
        var result = ExtractResult("""
            [HttpGet("{id:int}")] public int Find(int id) => 1;
            [HttpGet("{id:alpha}")] public int Find(string id) => 1;
            """);

        Assert.Empty(Warnings(result));
    }

    [Theory]
    // The suffix stands before a trailing "Async" (#228).
    [InlineData("""
        [HttpGet] public int LoadAsync() => 1;
        [HttpGet("{id}")] public int LoadAsync(int id) => 1;
        """, "LoadAsync", "LoadByIdAsync")]
    [InlineData("""
        [HttpGet("{id:int}")] public int FindAsync(int id) => 1;
        [HttpGet("{id:alpha}")] public int FindAsync(string id) => 1;
        """, "Find1Async", "Find2Async")]
    // A method that is called "Async" has no suffix to keep.
    [InlineData("""
        [HttpGet("fast")] public int Async() => 1;
        [HttpGet("slow")] public int Async(int id) => 1;
        """, "AsyncFast", "AsyncSlow")]
    // Every letter an identifier may have is kept, not only the ASCII ones.
    [InlineData("""
        [HttpGet("über")] public int Zeige() => 1;
        [HttpGet("größe/{id}")] public int Zeige(int id) => 1;
        """, "ZeigeGröße", "ZeigeÜber")]
    [InlineData("""
        [HttpGet("表示")] public int Show() => 1;
        [HttpGet("一覧")] public int Show(int id) => 1;
        """, "Show一覧", "Show表示")]
    public void A_Derived_Name_Is_A_Valid_Identifier_With_The_Suffix_In_Its_Place(string actions, params string[] names)
        => Assert.Equal(names, ExtractResult(actions).Model.Rest.Single().Operations.Select(o => o.Name));
}
