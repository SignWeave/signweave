namespace SignWeave.Tests.Shared;

/// <summary>
/// A backend whose client has no REST operation, for the generator tests of #224: a hub, and a
/// controller that a target can exclude. With <see cref="WithoutController"/> the backend has
/// the hub alone.
/// </summary>
internal static class HubOnlyBackend
{
    private const string Hub = """
        using System.Threading.Tasks;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.AspNetCore.SignalR;

        namespace Feeds;

        public sealed record Entry(int Id, string Text);

        public interface IFeedReceiver
        {
            Task Added(Entry entry);
        }

        public sealed class FeedHub : Hub<IFeedReceiver>
        {
            public Task<Entry> Latest() => Task.FromResult(new Entry(1, "one"));
        }
        """;

    /// <summary>The hub alone.</summary>
    public const string WithoutController = Hub;

    /// <summary>The hub and a controller, which <see cref="ExcludingTheController"/> leaves out of a target.</summary>
    public const string WithController = Hub + """

        public sealed record Report(string Title);

        [ApiController, Route("api/reports")]
        public sealed class ReportsController : ControllerBase
        {
            [HttpGet] public Report Get() => new("weekly");
        }
        """;

    /// <summary>A <c>signweave.yaml</c> whose target of the given adapter leaves the controller out.</summary>
    public static string ExcludingTheController(string adapter) => $"""
        targets:
          - name: {adapter}
            adapter: {adapter}
            exclude:
              - Feeds.ReportsController
        """;
}
