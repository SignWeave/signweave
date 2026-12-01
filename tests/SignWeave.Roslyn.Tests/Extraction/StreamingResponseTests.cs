using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #268: an action that visibly streams its response (server-sent events) is left out of the
/// clients, and warning <c>SW2019</c> says so. What is visible is the signature and the
/// attributes; an action that only its code makes a stream is not detected.
/// </summary>
public sealed class StreamingResponseTests
{
    [Theory]
    [InlineData("""[HttpGet, Produces("text/event-stream")] public async Task Stream(CancellationToken ct) => await Task.Delay(1, ct);""", "")]
    [InlineData("""[HttpGet, Produces("TEXT/Event-Stream; charset=utf-8")] public Task Stream() => Task.CompletedTask;""", "")]
    [InlineData("""[HttpGet, Produces("application/json", "text/event-stream")] public Task Stream() => Task.CompletedTask;""", "")]
    [InlineData("[HttpGet] public Task Stream() => Task.CompletedTask;", """, Produces("text/event-stream")""")]
    [InlineData("""[HttpGet, ProducesResponseType(typeof(void), 200, "text/event-stream")] public IActionResult Stream() => new EmptyResult();""", "")]
    // A type named for the stream: left out all the same.
    [InlineData("""[HttpGet, ProducesResponseType(typeof(Item), 200, "text/event-stream")] public IActionResult Stream() => new EmptyResult();""", "")]
    [InlineData("""[HttpGet, Produces("text/event-stream")] public ActionResult<Item> Stream() => new Item(1);""", "")]
    [InlineData("[HttpGet] public ServerSentEventsResult<string> Stream(CancellationToken ct) => TypedResults.ServerSentEvents(Ticks(ct));", "")]
    [InlineData("[HttpGet] public async Task<ServerSentEventsResult<Item>> Stream() { await Task.Yield(); return TypedResults.ServerSentEvents(Items()); }", "")]
    [InlineData("[HttpGet] public Results<ServerSentEventsResult<string>, NotFound> Stream(CancellationToken ct) => TypedResults.ServerSentEvents(Ticks(ct));", "")]
    public void An_Action_That_Streams_Warns(string action, string controllerAttributes)
    {
        var result = Extract(action, controllerAttributes);

        var warning = Assert.Single(result.Diagnostics, d => d.Code == "SW2019");
        Assert.Equal("Events.Stream", warning.Subject);
        Assert.Contains("Stream", warning.Message);
        Assert.Contains("left out", warning.Message);
        Assert.Contains("EventSource", warning.Message);
        Assert.Contains("/events", warning.Message);
        // The whole operation is left out, and with its only action the controller; so is a
        // type only the stream names.
        Assert.Empty(result.Model.Rest);
        Assert.DoesNotContain(result.Model.Types, t => t.Name == "Item");
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SW2006");
    }

    [Theory]
    // Only the action's code makes it a stream: nothing in the signature says so.
    [InlineData("""[HttpGet] public async Task Stream() { Response.ContentType = "text/event-stream"; await Response.WriteAsync("data: x\n\n"); }""")]
    // MVC writes an async enumerable as one JSON array, which the client reads to its end.
    [InlineData("[HttpGet] public IAsyncEnumerable<Item> Stream() => Items();")]
    [InlineData("""[HttpGet, Produces("application/json")] public Task Stream() => Task.CompletedTask;""")]
    public void An_Action_Whose_Signature_Shows_No_Stream_Does_Not_Warn(string action)
    {
        var result = Extract(action);

        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SW2019");
    }

    [Fact]
    public void An_Async_Enumerable_Stays_A_List()
    {
        var result = Extract("[HttpGet] public IAsyncEnumerable<Item> Stream() => Items();");

        var arm = Assert.Single(Assert.Single(Assert.Single(result.Model.Rest).Operations).Responses);
        Assert.IsType<ListTypeRef>(arm.Type);
    }

    [Fact]
    public void An_Excluded_Action_Does_Not_Warn()
    {
        Assert.DoesNotContain(
            Extract("""[HttpGet, ClientExclude, Produces("text/event-stream")] public Task Stream() => Task.CompletedTask;""").Diagnostics,
            d => d.Code == "SW2019");
    }

    private static ExtractionResult Extract(string action, string controllerAttributes = "")
    {
        var compilation = CompilationFixture.Build($$"""
            using System.Collections.Generic;
            using System.Runtime.CompilerServices;
            using System.Threading;
            using System.Threading.Tasks;
            using Microsoft.AspNetCore.Http;
            using Microsoft.AspNetCore.Http.HttpResults;
            using Microsoft.AspNetCore.Mvc;
            using SignWeave;

            namespace Test;

            public sealed record Item(int Id);

            [ApiController, Route("events"){{controllerAttributes}}]
            public sealed class EventsController : ControllerBase
            {
                {{action}}

                private static async IAsyncEnumerable<string> Ticks([EnumeratorCancellation] CancellationToken ct)
                {
                    while (!ct.IsCancellationRequested)
                    {
                        yield return "tick";
                        await Task.Delay(100, ct);
                    }
                }

                private static async IAsyncEnumerable<Item> Items()
                {
                    await Task.Yield();
                    yield return new Item(1);
                }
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
}
