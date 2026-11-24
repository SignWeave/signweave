using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #209: the name model binding reads a parameter under, when an attribute gives it another one
/// than its own (<c>[FromQuery(Name = …)]</c>, <c>[FromRoute(Name = …)]</c>,
/// <c>[FromHeader(Name = …)]</c>, <c>[ModelBinder(Name = …)]</c>). The parameter keeps its own
/// name for the client method.
/// </summary>
public sealed class ExplicitParameterNameTests
{
    private static RestOperation Extract(string action)
    {
        var compilation = CompilationFixture.Build($$"""
            using Microsoft.AspNetCore.Mvc;
            namespace Test;
            [ApiController, Route("orders")] public sealed class OrdersController : ControllerBase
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

    private static string Describe(RestOperation operation)
        => string.Join(" ", operation.Parameters.Select(p => $"{p.Location}:{p.Name}" + (p.BinderName is { } name ? $"[{name}]" : "")));

    [Theory]
    [InlineData("[HttpGet] public int Get([FromQuery(Name = \"q\")] string term) => 1;", "Query:term[q]")]
    [InlineData("[HttpGet] public int Get([ModelBinder(Name = \"n\")] int? count = null) => 1;", "Query:count[n]")]
    [InlineData("[HttpGet] public int Get([FromQuery(Name = \"tag\")] string[]? tags = null) => 1;", "Query:tags[tag]")]
    [InlineData("[HttpGet(\"{id}\")] public int Get([FromRoute(Name = \"id\")] int orderId) => 1;", "Path:orderId[id]")]
    [InlineData("[HttpGet] public int Get([FromHeader(Name = \"X-Trace\")] string? trace = null) => 1;", "Header:trace[X-Trace]")]
    public void An_Explicit_Name_Is_The_Name_The_Parameter_Is_Bound_Under(string action, string expected)
        => Assert.Equal(expected, Describe(Extract(action)));

    [Theory]
    // Without an attribute that says where the value is from, the explicit name is what is
    // looked up in the route: a placeholder of that name makes it a path parameter.
    [InlineData("[HttpGet(\"{id}\")] public int Get([ModelBinder(Name = \"id\")] int orderId) => 1;", "Path:orderId[id]")]
    // And a placeholder with the parameter's own name does not: the binder reads "x".
    [InlineData("[HttpGet(\"{id}\")] public int Get([ModelBinder(Name = \"x\")] int id) => 1;", "Query:id[x]")]
    public void The_Explicit_Name_Is_What_Is_Matched_With_The_Route(string action, string expected)
        => Assert.Equal(expected, Describe(Extract(action)));

    [Theory]
    [InlineData("[HttpGet(\"{id}\")] public int Get(int id, [FromQuery] string term) => 1;", "Path:id Query:term")]
    [InlineData("[HttpGet] public int Get([FromQuery(Name = \"term\")] string term) => 1;", "Query:term")]
    [InlineData("[HttpGet] public int Get([FromQuery(Name = \"\")] string term) => 1;", "Query:term")]
    public void A_Parameter_Without_Another_Name_Has_None(string action, string expected)
        => Assert.Equal(expected, Describe(Extract(action)));
}
