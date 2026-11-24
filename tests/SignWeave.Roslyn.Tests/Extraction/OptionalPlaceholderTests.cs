using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;
using SignWeave.Routing;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #177, ADR 0030: which placeholders a route matches without, and that a parameter the route
/// needs is required in the model. What ASP.NET Core matches is pinned by
/// <c>OptionalPlaceholderRoundTripTests</c> in the .NET generator's tests.
/// </summary>
public sealed class OptionalPlaceholderTests
{
    /// <summary>Each placeholder with what is left out with it, or <c>needed</c>; every one may have no value.</summary>
    private static string Slots(string template)
    {
        var parts = RouteTemplate.Parse(template);
        var slots = RouteTemplate.Slots(parts, takesValue: _ => true, mayHaveNoValue: part => part.IsOptional || part.HasDefault || part.IsCatchAll);
        return string.Join(" ", slots.Where(slot => slot is not null).Select(slot =>
            slot!.Part.ParameterName + ":" + (slot.CanBeLeftOut ? "\"" + slot.Separator + "\"" : "needed")
            + (slot.Later.Count > 0 ? "+" + string.Join("+", slot.Later.Select(later => later.ParameterName)) : "")
            + (slot.CanBeDotSegment ? "!" : "")));
    }

    [Theory]
    // A whole segment at the end of the path is left out with its "/".
    [InlineData("opt/{id?}", "id:\"/\"!")]
    [InlineData("def/{page=1}", "page:\"/\"!")]
    [InlineData("files/{*path}", "path:\"/\"!")]
    [InlineData("two/{a?}/{b?}", "a:\"/\"+b! b:\"/\"!")]
    // Not at the end: needed.
    [InlineData("mid/{x?}/tail", "x:needed!")]
    [InlineData("def/{x=1}/tail", "x:needed!")]
    // An optional placeholder behind a dot is left out with the dot, wherever its segment
    // stands. Without it the placeholder before the dot is its segment alone ("!").
    [InlineData("files/{name}.{ext?}", "name:needed! ext:\".\"")]
    [InlineData("docs/{name}.{ext?}/meta", "name:needed! ext:\".\"")]
    [InlineData("parts/{a}.{b}.{c?}", "a:needed b:needed c:\".\"")]
    // It does not take part in what is left out before it.
    [InlineData("x/{a?}/{name}.{ext?}", "a:needed! name:needed! ext:\".\"")]
    // A default value does not make a part of a segment one the route matches without.
    [InlineData("typed/{name}.{ext=txt}", "name:needed ext:needed")]
    [InlineData("v{version=1}", "version:needed")]
    public void A_Route_Matches_Without_A_Placeholder_In_Two_Places(string template, string expected)
        => Assert.Equal(expected, Slots(template));

    /// <summary>As <see cref="Slots"/>, for a template whose placeholders in <paramref name="without"/> have no parameter.</summary>
    private static string SlotsWithout(string template, params string[] without)
    {
        var parts = RouteTemplate.Parse(template);
        var slots = RouteTemplate.Slots(
            parts, takesValue: part => !without.Contains(part.ParameterName), mayHaveNoValue: part => part.IsOptional || part.HasDefault || part.IsCatchAll);
        return string.Join(" ", parts.Select((part, i) => (part, slot: slots[i])).Where(x => x.part.ParameterName is not null).Select(x =>
            x.part.ParameterName + ":" + (x.slot is null ? "as written" : x.slot.IsLeftOutAlways ? "dropped \"" + x.slot.Separator + "\"" : x.slot.CanBeLeftOut ? "\"" + x.slot.Separator + "\"" : "needed")
            + (x.slot is { CanBeDotSegment: true } ? "!" : "")));
    }

    [Theory]
    // #177: a placeholder without a parameter that the route matches without is never sent.
    [InlineData("fmt/{id}.{format?}", "id:needed! format:dropped \".\"", "format")]
    [InlineData("paged/{id}/{page?}", "id:needed! page:dropped \"/\"", "page")]
    [InlineData("sized/{id}/{size=10}", "id:needed! size:dropped \"/\"", "size")]
    [InlineData("files/{*path}", "path:dropped \"/\"", "path")]
    [InlineData("two/{a?}/{b?}", "a:dropped \"/\" b:dropped \"/\"", "a", "b")]
    // The one before it can then be left out like the last.
    [InlineData("two/{a?}/{b?}", "a:\"/\"! b:dropped \"/\"", "b")]
    // One the route needs stays as written: not at the end, or before a value that may be sent.
    [InlineData("lang/{culture}/hello", "culture:as written", "culture")]
    [InlineData("mid/{x?}/tail", "x:as written", "x")]
    [InlineData("two/{a?}/{b?}", "a:as written b:\"/\"!", "a")]
    [InlineData("typed/{name}.{ext=txt}", "name:needed ext:as written", "ext")]
    public void A_Placeholder_Without_A_Parameter_Is_Dropped_Where_The_Route_Matches_Without_It(string template, string expected, params string[] without)
        => Assert.Equal(expected, SlotsWithout(template, without));

    private static RestOperation Extract(string action)
    {
        var compilation = CompilationFixture.Build($$"""
            using Microsoft.AspNetCore.Mvc;
            namespace Test;
            [ApiController, Route("o")]
            public sealed class FilesController : ControllerBase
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
        }).Model.Rest.Single().Operations.Single();
    }

    /// <summary>Each parameter by name, an optional one in brackets and one that admits null with a "?".</summary>
    private static string Describe(RestOperation operation)
        => string.Join(" ", operation.Parameters.Select(p => (p.IsRequired ? "" : "[") + p.Name + (p.IsNullable ? "?" : "") + (p.IsRequired ? "" : "]")));

    [Theory]
    // The route does not match without the value, so the parameter is required. Whether it
    // admits null is the action's business and stays.
    [InlineData("[HttpGet(\"mid/{x?}/tail\")] public int Mid(string? x = null) => 1;", "x?")]
    [InlineData("[HttpGet(\"def/{x=1}/tail\")] public int Def(int x = 1) => 1;", "x")]
    [InlineData("[HttpGet(\"typed/{name}.{ext=txt}\")] public int Typed(string name, string? ext = null) => 1;", "name ext?")]
    [InlineData("[HttpGet(\"a/{x?}/{y}\")] public int Pair(int y, string? x = null) => 1;", "y x?")]
    // A query parameter that fills a placeholder the route needs.
    [InlineData("[HttpGet(\"mid/{x}/tail\")] public int Mid([FromQuery] string? x = null) => 1;", "x?")]
    public void A_Parameter_The_Route_Needs_Is_Required(string action, string expected)
        => Assert.Equal(expected, Describe(Extract(action)));

    [Theory]
    [InlineData("[HttpGet(\"opt/{id?}\")] public int Opt(string? id = null) => 1;", "[id?]")]
    [InlineData("[HttpGet(\"last/{x=7}\")] public int Last(int x = 1) => 1;", "[x]")]
    [InlineData("[HttpGet(\"files/{name}.{ext?}\")] public int File(string name, string? ext = null) => 1;", "name [ext?]")]
    [InlineData("[HttpGet(\"docs/{name}.{ext?}/meta\")] public int Meta(string name, string? ext = null) => 1;", "name [ext?]")]
    [InlineData("[HttpGet(\"two/{a?}/{b?}\")] public int Two(string? a = null, string? b = null) => 1;", "[a?] [b?]")]
    [InlineData("[HttpGet(\"blobs/{**rest}\")] public int Blob(string? rest = null) => 1;", "[rest?]")]
    // A query parameter stays as the action declares it.
    [InlineData("[HttpGet(\"mid/{x}/tail\")] public int Mid(string x, int? page = null) => 1;", "x [page?]")]
    public void A_Parameter_The_Route_Matches_Without_Stays_Optional(string action, string expected)
        => Assert.Equal(expected, Describe(Extract(action)));

    private static string[] Unfilled(string action)
    {
        var compilation = CompilationFixture.Build($$"""
            using Microsoft.AspNetCore.Mvc;
            namespace Test;
            public record Item(int Id);
            [ApiController, Route("o/{tenant}")]
            public sealed class FilesController : ControllerBase
            {
                {{action}}
            }
            """);
        return SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Test",
            Target = "typescript",
        }).Diagnostics.Where(d => d.Code == "SW2012").Select(d => d.Message).ToArray();
    }

    [Fact]
    public void A_Placeholder_The_Route_Needs_And_Nothing_Fills_Is_Reported_Once()
    {
        // In the controller's route, read from the route data by a filter or the action.
        Assert.Equal(
            [
                "Nothing fills the placeholder '{tenant}' of the route 'o/{tenant}/items/{id}': the action has no parameter for it, and the route does not match without it. "
                + "It is sent as written. Give the action a parameter of that name, or take the placeholder out of the template.",
            ],
            Unfilled("[HttpGet(\"items/{id}\")] public int Get(int id) => 1;"));

        // A parameter of that name that is the body has its own message, and no second one.
        var body = Unfilled("[HttpPost(\"items\")] public int Post(Item tenant) => 1;");
        Assert.StartsWith("'tenant' is read from the request body, not from the route", Assert.Single(body));
    }

    [Theory]
    [InlineData("[HttpGet(\"items\")] public int Get(string tenant) => 1;")]
    [InlineData("[HttpGet(\"items/{id}.{format?}\")] public int Get(string tenant, int id) => 1;")]
    [InlineData("[HttpGet(\"items/{page?}\")] public int Get(string tenant) => 1;")]
    [InlineData("[HttpGet(\"items/{page=1}\")] public int Get(string tenant) => 1;")]
    [InlineData("[HttpGet(\"files/{*path}\")] public int Get(string tenant) => 1;")]
    public void A_Placeholder_That_Is_Filled_Or_Left_Out_Is_Not_Reported(string action)
        => Assert.Empty(Unfilled(action));
}