using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #227, ADR 0028: an action's route is what its <c>[Route]</c> and HTTP method attributes make
/// together. What attribute routing does with each combination is pinned against ApiExplorer by
/// <c>ActionRouteRoundTripTests</c> in the .NET generator's tests.
/// </summary>
public sealed class ActionRouteTests
{
    private static ExtractionResult ExtractResult(string actions, string controllerAttributes = "[ApiController, Route(\"api/r\")]")
    {
        var compilation = CompilationFixture.Build($$"""
            using Microsoft.AspNetCore.Mvc;
            namespace Test;
            {{controllerAttributes}}
            public class RoutesController : ControllerBase
            {
                {{actions}}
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

    /// <summary><c>VERB prefix|path</c> of the one operation; <c>none</c> without one.</summary>
    private static string Route(ExtractionResult result)
        => result.Model.Rest.SelectMany(r => r.Operations.Select(o => $"{o.Method.ToString().ToUpperInvariant()} {r.RoutePrefix}|{o.Path}")).SingleOrDefault() ?? "none";

    private static string[] Warnings(ExtractionResult result)
        => result.Diagnostics.Where(d => d.Code is "SW2014" or "SW2015").Select(d => $"{d.Code} {d.Subject}: {d.Message}").ToArray();

    [Theory]
    // [Route] gives the template, the attribute without one the HTTP method.
    [InlineData("[HttpGet, Route(\"first\")] public int Get() => 1;", "GET api/r|first")]
    [InlineData("[Route(\"first\"), HttpPost] public int Get() => 1;", "POST api/r|first")]
    [InlineData("[HttpGet, Route(\"item/{id}\")] public int Get(int id) => 1;", "GET api/r|item/{id}")]
    [InlineData("[AcceptVerbs(\"DELETE\"), Route(\"accepted\")] public int Get() => 1;", "DELETE api/r|accepted")]
    [InlineData("[AcceptVerbs(\"put\", Route = \"accept\")] public int Get() => 1;", "PUT api/r|accept")]
    // An absolute template replaces the controller's.
    [InlineData("[HttpGet, Route(\"/abs\")] public int Get() => 1;", "GET api/r|/abs")]
    [InlineData("[HttpGet, Route(\"~/tilde\")] public int Get() => 1;", "GET api/r|/tilde")]
    // A token in it is replaced.
    [InlineData("[HttpGet, Route(\"x/[controller]\")] public int Get() => 1;", "GET api/r|x/Routes")]
    // As before.
    [InlineData("[HttpGet] public int Get() => 1;", "GET api/r|")]
    [InlineData("[HttpGet(\"tpl\")] public int Get() => 1;", "GET api/r|tpl")]
    public void A_Route_Attribute_And_An_Http_Method_Attribute_Make_One_Route(string action, string expected)
    {
        var result = ExtractResult(action);

        Assert.Equal(expected, Route(result));
        Assert.Empty(Warnings(result));
    }

    [Theory]
    // Several templates.
    [InlineData(
        "[HttpPost, Route(\"one\"), Route(\"two\")] public int Do() => 1;",
        "POST api/r|one", "The action has 2 routes. The client method is for the first, POST /api/r/one; it does not call POST /api/r/two.")]
    [InlineData(
        "[HttpGet(\"a\"), HttpGet(\"b\")] public int Do() => 1;",
        "GET api/r|a", "The action has 2 routes. The client method is for the first, GET /api/r/a; it does not call GET /api/r/b.")]
    // A [Route] next to a templated HTTP method attribute answers every method.
    [InlineData(
        "[HttpGet(\"tpl\"), Route(\"extra\")] public int Do() => 1;",
        "GET api/r|tpl", "The action has 2 routes. The client method is for the first, GET /api/r/tpl; it does not call any method /api/r/extra.")]
    [InlineData(
        "[Route(\"extra\"), HttpGet(\"tpl\")] public int Do() => 1;",
        "GET api/r|tpl", "The action has 2 routes. The client method is for the first, GET /api/r/tpl; it does not call any method /api/r/extra.")]
    // Several HTTP methods.
    [InlineData(
        "[HttpGet, HttpPost, Route(\"verbs\")] public int Do() => 1;",
        "GET api/r|verbs", "The action has 2 routes. The client method is for the first, GET /api/r/verbs; it does not call POST /api/r/verbs.")]
    [InlineData(
        "[HttpGet(\"g\"), HttpPost(\"p\")] public int Do() => 1;",
        "GET api/r|g", "The action has 2 routes. The client method is for the first, GET /api/r/g; it does not call POST /api/r/p.")]
    [InlineData(
        "[AcceptVerbs(\"PUT\", \"PATCH\", Route = \"accept\")] public int Do() => 1;",
        "PUT api/r|accept", "The action has 2 routes. The client method is for the first, PUT /api/r/accept; it does not call PATCH /api/r/accept.")]
    public void Of_Several_Routes_The_First_Is_The_Client_Methods_And_The_Others_Are_Named(string action, string expected, string warning)
    {
        var result = ExtractResult(action);

        Assert.Equal(expected, Route(result));
        Assert.Equal(["SW2014 Routes.Do: " + warning], Warnings(result));
    }

    [Theory]
    [InlineData(
        "[Route(\"plain\")] public int NoVerb() => 1;",
        "The action has no HTTP method attribute, so it answers every HTTP method at /api/r/plain and nothing says which one a client is to send. "
        + "It is left out of the client. Add [HttpGet], [HttpPost] or the attribute of the method it is for.")]
    [InlineData(
        "public int NoVerb() => 1;",
        "The action has no HTTP method attribute, so it answers every HTTP method at /api/r and nothing says which one a client is to send. "
        + "It is left out of the client. Add [HttpGet], [HttpPost] or the attribute of the method it is for.")]
    [InlineData(
        "[AcceptVerbs(\"TRACE\")] public int NoVerb() => 1;",
        "The action answers TRACE /api/r: no HTTP method a generated client sends. It is left out of the client.")]
    public void An_Action_Without_An_Http_Method_Is_Left_Out_And_Reported(string action, string warning)
    {
        var result = ExtractResult(action);

        Assert.Equal("none", Route(result));
        Assert.Equal(["SW2015 Routes.NoVerb: " + warning], Warnings(result));
    }

    [Theory]
    // Conventional routing is not read: without a template anywhere nothing is reported.
    [InlineData("public int Index() => 1;", "")]
    // Excluded and non-actions report nothing.
    [InlineData("[Route(\"plain\"), SignWeave.ClientExclude] public int NoVerb() => 1;", "[ApiController, Route(\"api/r\")]")]
    [InlineData("[NonAction] public int Helper() => 1;", "[ApiController, Route(\"api/r\")]")]
    public void What_Is_No_Action_Of_The_Client_Reports_Nothing(string action, string controllerAttributes)
    {
        var result = ExtractResult(action, controllerAttributes);

        Assert.Equal("none", Route(result));
        Assert.Empty(Warnings(result));
    }

    [Fact]
    public void Two_Actions_With_A_Route_Attribute_Each_Have_Their_Own_Route()
    {
        // Both used to be read as GET api/r.
        var resource = ExtractResult("""
            [HttpGet, Route("first")] public int First() => 1;
            [HttpGet, Route("second")] public int Second() => 1;
            """).Model.Rest.Single();

        Assert.Equal(["First: first", "Second: second"], resource.Operations.Select(o => $"{o.Name}: {o.Path}"));
    }
}
