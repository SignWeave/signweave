using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #209: the name model binding reads a parameter under, when an attribute gives it another one
/// than its own (<c>[FromQuery(Name = …)]</c>, <c>[FromRoute(Name = …)]</c>,
/// <c>[FromHeader(Name = …)]</c>, <c>[ModelBinder(Name = …)]</c>), and where it is read from.
/// The parameter keeps its own name for the client method. What the framework does in each case
/// is pinned by <c>QueryObjectBindingTests</c> in the .NET generator's tests, and both clients
/// are taken through the same cases there (<c>QueryObjectCases</c>).
/// </summary>
public sealed class ExplicitParameterNameTests
{
    private static ExtractionResult ExtractResult(string action, bool apiController = true)
    {
        var compilation = CompilationFixture.Build($$"""
            using Microsoft.AspNetCore.Mvc;
            namespace Test;
            {{(apiController ? "[ApiController]" : "")}}
            [Route("orders")] public sealed class OrdersController : ControllerBase
            {
                {{action}}
            }
            """);
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));

        return SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Test",
            Target = "typescript",
        });
    }

    private static RestOperation Extract(string action, bool apiController = true)
        => ExtractResult(action, apiController).Model.Rest.Single().Operations.Single();

    /// <summary><c>Location:name</c>, then the explicit name in brackets and a placeholder the parameter fills besides in braces.</summary>
    private static string Describe(RestOperation operation)
        => string.Join(" ", operation.Parameters.Select(p =>
            $"{p.Location}:{p.Name}" + (p.BinderName is { } name ? $"[{name}]" : "") + (p.FillsPlaceholder is { } placeholder ? $"{{{placeholder}}}" : "")));

    private static IEnumerable<string> Unreachable(ExtractionResult result)
        => result.Diagnostics.Where(d => d.Code == "SW2008").Select(d => $"{d.Subject}: {d.Message}");

    [Theory]
    [InlineData("[HttpGet] public int Get([FromQuery(Name = \"q\")] string term) => 1;", "Query:term[q]")]
    [InlineData("[HttpGet] public int Get([ModelBinder(Name = \"n\")] int? count = null) => 1;", "Query:count[n]")]
    [InlineData("[HttpGet] public int Get([FromQuery(Name = \"tag\")] string[]? tags = null) => 1;", "Query:tags[tag]")]
    [InlineData("[HttpGet(\"{id}\")] public int Get([FromRoute(Name = \"id\")] int orderId) => 1;", "Path:orderId[id]")]
    [InlineData("[HttpGet] public int Get([FromHeader(Name = \"X-Trace\")] string? trace = null) => 1;", "Header:trace[X-Trace]")]
    public void An_Explicit_Name_Is_The_Name_The_Parameter_Is_Bound_Under(string action, string expected)
    {
        Assert.Equal(expected, Describe(Extract(action, apiController: true)));
        Assert.Equal(expected, Describe(Extract(action, apiController: false)));
    }

    [Theory]
    [InlineData("[HttpGet(\"{id}\")] public int Get(int id, [FromQuery] string term) => 1;", "Path:id Query:term")]
    [InlineData("[HttpGet] public int Get([FromQuery(Name = \"term\")] string term) => 1;", "Query:term")]
    [InlineData("[HttpGet] public int Get([FromQuery(Name = \"\")] string term) => 1;", "Query:term")]
    public void A_Parameter_Without_Another_Name_Has_None(string action, string expected)
        => Assert.Equal(expected, Describe(Extract(action)));

    // ── Without an attribute that says where the value is from ──

    [Fact]
    public void Under_ApiController_The_Parameters_Own_Name_Decides_The_Source()
    {
        // "orderId" is no placeholder, so the value is read from the query, under "id". The
        // placeholder {id} has no parameter then; the value fills it too, to reach the route.
        Assert.Equal("Query:orderId[id]{id}", Describe(Extract("[HttpGet(\"{id}\")] public int Get([ModelBinder(Name = \"id\")] int orderId) => 1;")));

        // "id" is a placeholder, so the value is read from the route, under "x", which is none:
        // the action never gets it. It still fills {id}, and a warning says what happens.
        var result = ExtractResult("[HttpGet(\"{id}\")] public int Get([ModelBinder(Name = \"x\")] int id) => 1;");
        Assert.Equal("Path:id", Describe(result.Model.Rest.Single().Operations.Single()));
        Assert.Equal(
            ["Orders.Get: 'id' is read from the route under the name 'x', which no placeholder of the route has, so the action never gets its value. "
                + "The value still fills the placeholder '{id}', which nothing else does. Give the parameter the name of a placeholder, or read it from the query."],
            Unreachable(result));
    }

    [Fact]
    public void In_A_Plain_Controller_The_Explicit_Name_Is_Looked_Up_In_The_Route_Then_In_The_Query()
    {
        Assert.Equal("Path:orderId[id]", Describe(Extract("[HttpGet(\"{id}\")] public int Get([ModelBinder(Name = \"id\")] int orderId) => 1;", apiController: false)));

        // Read from the query under "x"; the value fills {id} besides, which nothing else does.
        var result = ExtractResult("[HttpGet(\"{id}\")] public int Get([ModelBinder(Name = \"x\")] int id) => 1;", apiController: false);
        Assert.Equal("Query:id[x]{id}", Describe(result.Model.Rest.Single().Operations.Single()));
        Assert.Empty(Unreachable(result));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_Query_Parameter_Named_Like_A_Placeholder_Nothing_Fills_Fills_It(bool apiController)
        => Assert.Equal(
            "Query:orderId[id]{id} Query:size",
            Describe(Extract("[HttpGet(\"{id}\")] public int Get([FromQuery(Name = \"id\")] int orderId, [FromQuery] int size) => 1;", apiController)));

    [Fact]
    public void A_Placeholder_A_Path_Parameter_Fills_Is_Not_Filled_Twice()
        => Assert.Equal(
            "Path:id Query:other[ID]",
            Describe(Extract("[HttpGet(\"{id}\")] public int Get(int id, [FromQuery(Name = \"ID\")] int other) => 1;")));

    // ── Values that cannot reach the action ──

    [Fact]
    public void A_Route_Value_Under_A_Name_No_Placeholder_Has_Is_No_Parameter_Of_The_Client_Method()
    {
        var result = ExtractResult("[HttpGet(\"{id}\")] public int Get(int id, [FromRoute(Name = \"missing\")] int other) => 1;");

        Assert.Equal("Path:id", Describe(result.Model.Rest.Single().Operations.Single()));
        Assert.Equal(
            ["Orders.Get: 'other' is read from the route under the name 'missing', which no placeholder of the route has, so the action never gets its value. "
                + "It is not a parameter of the client method. Give the parameter the name of a placeholder, or read it from the query."],
            Unreachable(result));
    }

    [Fact]
    public void Of_Two_Parameters_That_Read_One_Query_Key_The_First_Is_Sent()
    {
        // Model binding gives both the first value of the key.
        var result = ExtractResult("[HttpGet] public int Get([FromQuery(Name = \"page\")] int p, [FromQuery] int Page, [FromQuery] int size) => 1;");

        Assert.Equal("Query:p[page] Query:size", Describe(result.Model.Rest.Single().Operations.Single()));
        Assert.Equal(
            ["Orders.Get: 'Page' reads the query key 'Page', which the parameter 'p' sends already: model binding gives both the same value. "
                + "It is not a parameter of the client method. Give the two parameters different names."],
            Unreachable(result));
    }

    [Fact]
    public void Of_Two_Parameters_That_Read_One_Route_Value_The_First_Fills_The_Placeholder()
    {
        var result = ExtractResult("[HttpGet(\"{id}\")] public int Get([FromRoute(Name = \"id\")] int orderId, int id) => 1;");

        Assert.Equal("Path:orderId[id]", Describe(result.Model.Rest.Single().Operations.Single()));
        Assert.Equal(
            ["Orders.Get: 'id' reads the route value 'id', which the parameter 'orderId' sends already: model binding gives both the same value. "
                + "It is not a parameter of the client method. Give the two parameters different names."],
            Unreachable(result));
    }
}
