namespace SignWeave.Tests.Shared;

/// <summary>
/// A backend with streams, for the generator tests of #59 and #65:
/// <list type="bullet">
///   <item>REST actions that return an <c>IAsyncEnumerable&lt;T&gt;</c>, and a DTO with one.
///   ASP.NET Core writes it as a JSON array, so a client reads a list.</item>
///   <item>A hub with streaming methods next to an ordinary one. Those that return a stream
///   are left out of a client; those that take one have that parameter untyped.</item>
/// </list>
/// </summary>
internal static class StreamBackend
{
    public const string Source = """
        using System.Collections.Generic;
        using System.Runtime.CompilerServices;
        using System.Threading;
        using System.Threading.Channels;
        using System.Threading.Tasks;
        using Microsoft.AspNetCore.Http.HttpResults;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.AspNetCore.SignalR;

        namespace Streams;

        public sealed record Item(int Id, string Name);

        public sealed record Batch(string Name, IAsyncEnumerable<Item> Items);

        [ApiController, Route("api/items")]
        public sealed class ItemsController : ControllerBase
        {
            [HttpGet("stream")]
            public async IAsyncEnumerable<Item> Stream([EnumeratorCancellation] CancellationToken ct = default)
            {
                await Task.Yield();
                yield return new Item(1, "one");
            }

            [HttpGet("task")] public Task<IAsyncEnumerable<Item>> TaskStream() => throw null!;
            [HttpGet("value-task")] public ValueTask<IAsyncEnumerable<Item>> ValueTaskStream() => throw null!;
            [HttpGet("action")] public ActionResult<IAsyncEnumerable<Item>> ActionStream() => throw null!;
            [HttpGet("typed")] public Results<Ok<IAsyncEnumerable<Item>>, NotFound> TypedStream() => throw null!;
            [HttpGet("batch")] public ActionResult<Batch> InBatch() => throw null!;
        }

        public interface IFeedClient
        {
            Task Tick(int count);
        }

        public sealed class FeedHub : Hub<IFeedClient>
        {
            public Task<int> Count() => Task.FromResult(0);

            public async IAsyncEnumerable<int> Counter(int count, [EnumeratorCancellation] CancellationToken ct)
            {
                await Task.Yield();
                yield return count;
            }

            public ChannelReader<Item> Messages(int count) => throw null!;
            public Task<ChannelReader<Item>> MessagesLater(int count) => throw null!;
            public Task<int> Upload(IAsyncEnumerable<string> lines) => throw null!;
            public Task UploadChannel(ChannelReader<string> lines) => throw null!;
        }
        """;
}
