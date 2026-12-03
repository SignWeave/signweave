using SignWeave.Config;
using SignWeave.Core.Diagnostics;
using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #296, ADR 0041: an operation classified as a query against its HTTP method's default, which
/// answers with a file, takes a file or streams, gets no TanStack Query entry, and SW2036 says so
/// for a vue or react target with <c>tanstackQuery: true</c>. A query by its HTTP method gets no
/// entry silently, also where an attribute or a pattern repeats that default.
/// </summary>
public sealed class QueryWithoutCacheEntryTests
{
    private const string Source = """
        using System.Threading.Tasks;
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Mvc;
        using SignWeave;

        namespace App.Api
        {
            [ApiController, Route("files")]
            public sealed class FilesController : ControllerBase
            {
                // A query by its method: no entry, and nothing said.
                [HttpGet("download")] public FileContentResult Download() => File(new byte[0], "text/plain");
                // A [ClientQuery] that repeats the default (SW2034 says to remove it): no SW2036 either.
                [HttpGet("report"), ClientQuery] public FileContentResult Report() => File(new byte[0], "text/plain");
                // Classified against the default: SW2036.
                [HttpPost("export"), ClientQuery] public FileContentResult Export() => File(new byte[0], "text/plain");
                [HttpPost("check"), ClientQuery] public int Check(IFormFile file) => 1;
                [HttpPost("live"), ClientQuery, Produces("text/event-stream")] public Task Live() => Task.CompletedTask;
                [HttpPost("preview")] public FileContentResult Preview() => File(new byte[0], "text/plain");
                // Cacheable: no warning.
                [HttpPost("search"), ClientQuery] public int[] Search(int[] ids) => ids;
            }
        }
        """;

    private static ExtractionResult Extract(string target, string? yaml)
    {
        var compilation = CompilationFixture.Build(Source);
        return SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "App",
            Target = target,
            Config = yaml is null ? null : ConfigLoader.Parse(yaml),
        });
    }

    private static IEnumerable<SignWeaveDiagnostic> Warnings(ExtractionResult result)
        => result.Diagnostics.Where(d => d.Descriptor == DiagnosticCatalog.QueryWithoutCacheEntry);

    [Theory]
    [InlineData("vue")]
    [InlineData("react")]
    public void An_Explicit_Query_With_A_File_Is_SW2036_With_The_Option(string adapter)
    {
        var result = Extract(adapter, $"targets:\n  - name: {adapter}\n    options:\n      tanstackQuery: true\n");

        Assert.Equal(
            [
                ("Files.Check", "The action is classified as a query, but it takes a file, so queries.ts has no query and no key for it. Call its client method (client.rest) directly: a file is not kept in a query cache."),
                ("Files.Export", "The action is classified as a query, but it answers with a file, so queries.ts has no query and no key for it. Call its client method (client.rest) directly: a file is not kept in a query cache."),
                // A stream has no method to call: the message points to its URL, as SW2019 does.
                ("Files.Live", "The action is classified as a query, but it streams its response, so queries.ts has no query and no key for it. The client has its URL but cannot call it: open an EventSource or a fetch on the URL that the member's url gives."),
            ],
            Warnings(result).Select(d => (d.Subject, d.Message)).OrderBy(t => t.Subject, StringComparer.Ordinal));
    }

    [Fact]
    public void A_ClientQuery_That_Repeats_The_Default_Is_SW2034_And_Not_SW2036()
    {
        // SW2034 says to remove the attribute; doing so must not change what SW2036 says.
        var result = Extract("vue", "targets:\n  - name: vue\n    options:\n      tanstackQuery: true\n");

        Assert.Contains(result.Diagnostics, d => d.Descriptor == DiagnosticCatalog.ClassificationRepeatsMethod && d.Subject == "Files.Report");
        Assert.DoesNotContain(Warnings(result), d => d.Subject == "Files.Report");
    }

    [Fact]
    public void A_Pattern_Of_Operations_Queries_Is_An_Explicit_Classification_Too()
    {
        var result = Extract("web", """
            targets:
              - name: web
                adapter: vue
                options:
                  tanstackQuery: true
            operations:
              queries:
                - App.Api.FilesController.Preview
            """);

        Assert.Contains(Warnings(result), d => d.Subject == "Files.Preview");
    }

    [Fact]
    public void A_Pattern_That_Matches_A_Query_By_Its_Method_Is_No_SW2036()
    {
        // The pattern repeats the default for Download (a GET), so it changes nothing there.
        var result = Extract("web", """
            targets:
              - name: web
                adapter: vue
                options:
                  tanstackQuery: true
            operations:
              queries:
                - App.Api.FilesController.Download
            """);

        Assert.DoesNotContain(Warnings(result), d => d.Subject == "Files.Download");
    }

    [Theory]
    [InlineData("vue", null)]
    [InlineData("vue", "targets:\n  - name: vue\n    options:\n      tanstackQuery: false\n")]
    [InlineData("react", "targets:\n  - name: react\n    options:\n      restWrappers: false\n")]
    [InlineData("typescript", null)]
    [InlineData("dotnet", null)]
    public void Without_The_Option_Nothing_Is_Said(string target, string? yaml)
        => Assert.Empty(Warnings(Extract(target, yaml)));

    [Fact]
    public void Which_Operations_Can_Be_Cached()
    {
        var result = Extract("vue", null);
        var cacheable = result.Model.Rest.Single().Operations.ToDictionary(o => o.Name, OperationKinds.IsCacheable);

        Assert.False(cacheable["Download"]);
        Assert.False(cacheable["Export"]);
        Assert.False(cacheable["Check"]);
        Assert.False(cacheable["Live"]);
        Assert.True(cacheable["Search"]);
    }
}
