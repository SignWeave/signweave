using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #268, #272: an action whose signature or attributes show that it streams server-sent events
/// has only its <c>…Url</c> method in the .NET client, with warning <c>SW2019</c>. One that only
/// its code makes a stream is generated, and a method that hands out its response does not read
/// an event stream: it returns once the headers are in. The backend is
/// <see cref="InlineBackends.Streams"/> on a local port.
/// </summary>
public sealed class StreamingRoundTripTests
{
    private static readonly Lazy<InlineDotNetClient> Client = new(() => InlineDotNetClient.Generate(InlineBackends.Streams));

    [Fact]
    public void A_Detected_Stream_Has_Its_Url_Only()
    {
        Assert.Equal(["HiddenArmAsync", "HiddenAsync", "NumbersAsync"], Client.Value.Methods("StreamsClient"));
        Assert.Equal(
            ["EventsLaterUrl", "EventsOrNoneUrl", "EventsUrl", "FilteredUrl", "HiddenArmUrl", "HiddenUrl", "NumbersUrl", "TicksOrNoneUrl", "TicksUrl", "TypedUrl"],
            Client.Value.UrlMethods("StreamsClient"));
        // A controller whose only action streams has a client with its URL only; a type that only
        // a stream's response or body names is not generated.
        Assert.Contains("class FeedClient", Client.Value.RestClients);
        Assert.Empty(Client.Value.Methods("FeedClient"));
        Assert.Equal(["GetUrl"], Client.Value.UrlMethods("FeedClient"));
        var contracts = Client.Value.Files.Single(f => f.RelativePath == "Contracts.cs").Contents;
        Assert.DoesNotContain("record Tick(", contracts);
        Assert.DoesNotContain("record Filter(", contracts);
        Assert.Equal(
            ["Feed.Get", "Streams.Events", "Streams.EventsLater", "Streams.EventsOrNone", "Streams.Filtered", "Streams.Ticks", "Streams.TicksOrNone", "Streams.Typed"],
            Client.Value.Diagnostics.Where(d => d.Code == "SW2019").Select(d => d.Subject).Order(StringComparer.Ordinal));
    }

    [Theory(Timeout = 60_000)]
    // An undetected stream on an untyped success, on a declared error status, and on one nobody declares.
    [InlineData(200, "Ok ")]
    [InlineData(404, "NotFound ")]
    [InlineData(500, "Unexpected 500 ")]
    public async Task An_Event_Stream_Is_Not_Read_Where_The_Response_Is_Handed_Out(int code, string answer)
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.Streams, listen: true);
        using var http = new HttpClient { BaseAddress = new Uri(backend.BaseUrl!) };
        var type = Client.Value.Type("StreamsClient");

        // Without the stream read, the call returns at once; reading it would never end.
        var call = (Task)type.GetMethod("HiddenArmAsync")!.Invoke(Activator.CreateInstance(type, http, null), [code, CancellationToken.None])!;
        await call.WaitAsync(TimeSpan.FromSeconds(10));
        var result = call.GetType().GetProperty("Result")!.GetValue(call);

        var shown = result switch
        {
            null => "null",
            _ when result.GetType().Name == "Unexpected" => $"Unexpected {result.GetType().GetProperty("Status")!.GetValue(result)} {result.GetType().GetProperty("Body")!.GetValue(result)}",
            _ when result.GetType().GetProperty("Value") is { } value => $"{result.GetType().Name} {value.GetValue(result)}",
            _ => result.GetType().Name,
        };
        Assert.Equal(answer, shown);
    }

    [Fact(Timeout = 60_000)]
    public async Task An_Async_Enumerable_Is_Read_To_Its_End()
    {
        // MVC writes it as one JSON array, and the client reads it as a list.
        await using var backend = await InlineBackend.HostAsync(InlineBackends.Streams, listen: true);
        using var http = new HttpClient { BaseAddress = new Uri(backend.BaseUrl!) };

        using (var response = await http.GetAsync("/api/streams/numbers"))
            Assert.Equal("application/json; charset=utf-8 [1,2,3]", $"{response.Content.Headers.ContentType} {await response.Content.ReadAsStringAsync()}");
        var numbers = (IEnumerable<int>)(await Client.Value.ResultAsync(http, "StreamsClient", "NumbersAsync"))!;

        Assert.Equal([1, 2, 3], numbers);
    }
}
