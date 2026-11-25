using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #175: a hub result or an event's argument that contains an <c>IAsyncEnumerable&lt;T&gt;</c>
/// makes the hub close the connection, because the JSON hub protocol serializes synchronously
/// (<c>HubStreamPayloadPremiseTests</c>). Such a method or event is left out with SW3021; a
/// controller writes such a member as an array, and a hub reads it into a list.
/// </summary>
public sealed class StreamPayloadTests
{
    private const string Source = """
        using System.Collections.Generic;
        using System.Threading.Tasks;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.AspNetCore.SignalR;
        using SignWeave;

        namespace Test;

        public record Wrapper(IAsyncEnumerable<int> Items);
        public record Nested(Wrapper Inner);
        public record Page(IReadOnlyList<IAsyncEnumerable<int>> Parts);

        public interface IFeedClient
        {
            Task Tick(IAsyncEnumerable<int> items);
            Task Wrapped(Wrapper wrapper);
            Task Plain(int n);
        }

        [HubSendEvent("declared", typeof(Nested))]
        public class FeedHub : Hub<IFeedClient>
        {
            public Task<Wrapper> Get() => default!;
            public Nested GetNested() => default!;
            public Task<IAsyncEnumerable<int>[]> Many() => default!;
            public Page GetPage() => default!;
            public Dictionary<string, IAsyncEnumerable<int>> Map() => default!;
            public Task<string> Take(Wrapper wrapper) => default!;
            public IAsyncEnumerable<int> Counter() => default!;
            public int Ping() => 1;
        }

        [ApiController, Route("feed")]
        public class FeedController : ControllerBase
        {
            [HttpGet] public ActionResult<Wrapper> Get() => default!;
        }
        """;

    private static ExtractionResult Extract()
    {
        var compilation = CompilationFixture.Build(Source);
        Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error));
        return SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Test",
            Target = "typescript",
            Config = SignWeave.Tests.Shared.TestConfig.WithoutValidationArm(),
        });
    }

    [Fact]
    public void A_Result_Or_An_Event_That_Contains_An_Async_Stream_Is_Left_Out()
    {
        var hub = Extract().Model.Hubs.Single();

        // Counter returns a stream itself: SW3002, as before.
        Assert.Equal(["Ping", "Take"], hub.ServerMethods.Select(m => m.Name).Order(StringComparer.Ordinal));
        Assert.Equal(["Plain"], hub.ReceiverMethods.Select(m => m.Name));
    }

    [Fact]
    public void Each_Is_Reported_With_Where_The_Stream_Is()
    {
        var reported = Extract().Diagnostics.Where(d => d.Code == "SW3021").ToDictionary(d => d.Subject, d => d.Message);

        Assert.Equal(
            ["FeedHub.Get", "FeedHub.GetNested", "FeedHub.GetPage", "FeedHub.Many", "FeedHub.Map", "FeedHub.Tick", "FeedHub.Wrapped", "FeedHub.declared"],
            reported.Keys.Order(StringComparer.Ordinal));
        Assert.Contains("Test.Wrapper.Items", reported["FeedHub.GetNested"], StringComparison.Ordinal);
        Assert.Contains("closes the connection", reported["FeedHub.Get"], StringComparison.Ordinal);
    }

    [Fact]
    public void A_Controller_And_A_Hub_Parameter_Keep_The_List()
    {
        var model = Extract().Model;

        var wrapper = Assert.IsType<RecordType>(model.Types.Single(t => t.Name == "Wrapper"));
        Assert.IsType<ListTypeRef>(wrapper.Fields.Single().Type);
        Assert.Single(model.Rest.Single().Operations);
    }
}
