using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #240: a <c>[FromHeader]</c> parameter is a parameter of the operation that a client sends as
/// a header. What the framework reads for one is pinned by <c>HeaderBindingTests</c> in the .NET
/// generator's tests.
/// </summary>
public sealed class HeaderParameterTests
{
    private static ExtractionResult ExtractResult(string action, string target = "typescript")
    {
        var compilation = CompilationFixture.Build($$"""
            using System;
            using System.Collections.Generic;
            using Microsoft.AspNetCore.Mvc;
            namespace Test;
            public enum Level { Low, High }
            public sealed class Trace { [FromHeader(Name = "X-Trace")] public string? Id { get; set; } }
            public sealed record Draft(string Title);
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
            Target = target,
        });
    }

    private static RestOperation Extract(string action, string target = "typescript")
        => ExtractResult(action, target).Model.Rest.Single().Operations.Single();

    /// <summary><c>Location:name</c>, the header in brackets, <c>?</c> for nullable and <c>=</c> for one a caller may leave out.</summary>
    private static string Describe(RestOperation operation)
        => string.Join(" ", operation.Parameters.Select(p =>
            $"{p.Location}:{p.Name}" + (p.BinderName is { } name ? $"[{name}]" : "") + (p.IsNullable ? "?" : "") + (p.IsRequired ? "" : "=")));

    private static IEnumerable<string> Reported(ExtractionResult result, string code)
        => result.Diagnostics.Where(d => d.Code == code).Select(d => $"{d.Subject}: {d.Message}");

    [Theory]
    [InlineData("[HttpGet] public int Get([FromHeader(Name = \"X-Tenant\")] string tenant) => 1;", "Header:tenant[X-Tenant]")]
    [InlineData("[HttpGet] public int Get([FromHeader] string tenantId) => 1;", "Header:tenantId")]
    // Nullable and optional are two things: without a default the caller has to pass the argument.
    [InlineData("[HttpGet] public int Get([FromHeader] string? tenant) => 1;", "Header:tenant?")]
    [InlineData("[HttpGet] public int Get([FromHeader] string tenant = \"none\", [FromHeader] int? n = null) => 1;", "Header:tenant= Header:n?=")]
    [InlineData("[HttpGet] public int Get([FromHeader] string[] tags, [FromHeader] IEnumerable<Level> levels) => 1;", "Header:tags Header:levels")]
    public void A_Header_Parameter_Is_A_Parameter_Of_The_Operation(string action, string expected)
    {
        Assert.Equal(expected, Describe(Extract(action)));
        Assert.Equal(expected, Describe(Extract(action, target: "dotnet")));
    }

    [Fact]
    public void A_Header_Parameter_Keeps_Its_Type()
    {
        var operation = Extract("[HttpGet] public int Get([FromHeader] Level level, [FromHeader] Guid id, [FromHeader] Version version) => 1;");

        Assert.IsType<NamedTypeRef>(operation.Parameters[0].Type);
        Assert.Equal(new PrimitiveRef(PrimitiveKind.Guid), operation.Parameters[1].Type);
        // A type the backend parses itself is its text (ADR 0028).
        Assert.Equal(new PrimitiveRef(PrimitiveKind.String), operation.Parameters[2].Type);
        Assert.Contains(ExtractResult("[HttpGet] public int Get([FromHeader] Level level) => 1;").Model.Types, t => t.Id.Value == "Test.Level");
    }

    [Theory]
    // An object: the binder reads the members that name a header themselves.
    [InlineData("[HttpGet] public int Get([FromHeader] Trace trace, int n) => 1;", "'trace' (Trace)")]
    [InlineData("[HttpGet] public int Get([FromHeader] Dictionary<string, string> tags, int n) => 1;", "'tags' (Dictionary<string, string>)")]
    [InlineData("[HttpGet] public int Get([FromHeader] Draft[] drafts, int n) => 1;", "'drafts' (Draft[])")]
    [InlineData("[HttpGet] public int Get([FromHeader] object any, int n) => 1;", "'any' (object)")]
    public void What_Is_Not_A_Value_Or_A_Collection_Of_Values_Is_Left_Out_And_Reported(string action, string named)
    {
        var result = ExtractResult(action);

        Assert.Equal("Query:n", Describe(result.Model.Rest.Single().Operations.Single()));
        var reported = Assert.Single(Reported(result, "SW2050"));
        Assert.StartsWith($"Orders.Get: {named} is read from headers member by member", reported);
    }

    [Fact]
    public void Of_Two_Parameters_For_One_Header_The_First_Is_Sent()
    {
        var result = ExtractResult("[HttpGet] public int Get([FromHeader(Name = \"X-Tenant\")] string a, [FromHeader(Name = \"x-tenant\")] string b) => 1;");

        Assert.Equal("Header:a[X-Tenant]", Describe(result.Model.Rest.Single().Operations.Single()));
        Assert.Equal(
            ["Orders.Get: 'b' reads the header 'x-tenant', which the parameter 'a' sends already: model binding gives both the same value. "
             + "It is not a parameter of the client method. Give the two parameters different headers."],
            Reported(result, "SW2008"));
    }

    [Theory]
    [InlineData("[HttpGet] public int Get([FromHeader] string origin) => 1;", "origin")]
    [InlineData("[HttpGet] public int Get([FromHeader(Name = \"Cookie\")] string cookies) => 1;", "Cookie")]
    [InlineData("[HttpGet] public int Get([FromHeader(Name = \"Sec-Fetch-Site\")] string site) => 1;", "Sec-Fetch-Site")]
    [InlineData("[HttpGet] public int Get([FromHeader(Name = \"proxy-authorization\")] string proxy) => 1;", "proxy-authorization")]
    public void A_Header_A_Browser_Sets_Itself_Is_Optional_In_The_TypeScript_Family(string action, string header)
    {
        foreach (var target in new[] { "typescript", "vue", "react" })
        {
            var result = ExtractResult(action, target);

            Assert.False(result.Model.Rest.Single().Operations.Single().Parameters.Single().IsRequired);
            Assert.Contains($"is read from the header '{header}', which a browser does not let a page set", Assert.Single(Reported(result, "SW2051")));
        }

        // HttpClient sends it.
        var dotnet = ExtractResult(action, "dotnet");
        Assert.True(dotnet.Model.Rest.Single().Operations.Single().Parameters.Single().IsRequired);
        Assert.Empty(Reported(dotnet, "SW2051"));
    }

    [Theory]
    // What the HTTP stack of the client writes itself for the request it builds. Which headers
    // those are differs: fetch owns the connection and the host, HttpClient the content headers.
    [InlineData("Content-Type", "typescript,vue,react,dotnet")]
    [InlineData("content-length", "typescript,vue,react,dotnet")]
    [InlineData("Transfer-Encoding", "typescript,vue,react,dotnet")]
    [InlineData("Host", "typescript,vue,react")]
    [InlineData("Connection", "typescript,vue,react")]
    [InlineData("Keep-Alive", "typescript,vue,react")]
    [InlineData("Upgrade", "typescript,vue,react")]
    [InlineData("Expect", "typescript,vue,react")]
    [InlineData("Content-Encoding", "dotnet")]
    [InlineData("Content-Disposition", "dotnet")]
    [InlineData("Last-Modified", "dotnet")]
    public void A_Header_The_Client_Sets_Itself_Is_No_Parameter(string header, string targets)
    {
        foreach (var target in new[] { "typescript", "vue", "react", "dotnet" })
        {
            var result = ExtractResult($"[HttpGet] public int Get([FromHeader(Name = \"{header}\")] string value, int n) => 1;", target);
            var leftOut = targets.Split(',').Contains(target);

            Assert.Equal(leftOut ? "Query:n" : "Header:value[" + header + "] Query:n", Describe(result.Model.Rest.Single().Operations.Single()));
            if (leftOut)
            {
                Assert.StartsWith(
                    $"Orders.Get: 'value' is read from the header '{header}', which the client sets itself for the request it builds",
                    Assert.Single(Reported(result, "SW2050")));
            }
            else
            {
                Assert.Empty(Reported(result, "SW2050"));
            }
        }
    }

    [Theory]
    [InlineData("bad name")]
    [InlineData("a\\\"b")]
    [InlineData("x:y")]
    [InlineData("grün")]
    public void A_Name_That_Is_No_Header_Name_Is_No_Parameter(string header)
    {
        var result = ExtractResult($"[HttpGet] public int Get([FromHeader(Name = \"{header}\")] string value, int n) => 1;");

        Assert.Equal("Query:n", Describe(result.Model.Rest.Single().Operations.Single()));
        Assert.Contains("which is no header name", Assert.Single(Reported(result, "SW2050")));
    }

    [Theory]
    [InlineData("[HttpGet] public int Get([FromHeader(Name = \"User-Agent\")] string agent) => 1;")]
    [InlineData("[HttpGet] public int Get([FromHeader(Name = \"If-Match\")] string etag) => 1;")]
    [InlineData("[HttpGet] public int Get([FromHeader] string authorization) => 1;")]
    public void Any_Other_Header_Is_What_The_Action_Says(string action)
    {
        var result = ExtractResult(action);

        Assert.True(result.Model.Rest.Single().Operations.Single().Parameters.Single().IsRequired);
        Assert.Empty(Reported(result, "SW2051"));
    }
}
