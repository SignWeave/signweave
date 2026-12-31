using SignWeave.Generators.DotNet.Tests.Fixtures;
using System.Reflection;
using System.Text;
using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #272: every operation of the .NET client has a <c>…Url</c> method next to <c>…Async</c>,
/// which gives the URL the call would request, with nothing sent. The backend is
/// <see cref="InlineBackends.OperationUrls"/> on a local port: each operation is called, and the
/// URL its <c>…Url</c> method gives is requested with a plain <see cref="HttpClient"/>. Both
/// reach the same action with the same values, the call requests exactly that URL, and what the
/// call refuses, the <c>…Url</c> method refuses with the same exception. A streaming operation
/// has the <c>…Url</c> method only, and a plain request on it reads the events.
/// </summary>
public sealed class OperationUrlRoundTripTests
{
    private static readonly Lazy<InlineDotNetClient> Client = new(() => InlineDotNetClient.Generate(InlineBackends.OperationUrls));

    [Fact(Timeout = 120_000)]
    public async Task The_Url_Reaches_What_The_Call_Reaches()
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.OperationUrls, listen: true);
        var recorder = new Recorder(new HttpClientHandler());
        using var http = new HttpClient(recorder) { BaseAddress = new Uri(backend.BaseUrl! + "/") };
        var links = Client.Value.Type("LinksClient");
        var client = Activator.CreateInstance(links, http, null)!;
        var shade = (string name) => Client.Value.Value("Shade", name);
        var lines = new List<string>();

        async Task Check(string name, string action, object?[] urlArguments, object?[]? callArguments = null, string? json = null)
        {
            callArguments ??= urlArguments;
            recorder.Sent = null;
            var called = await Describe(async () =>
            {
                var task = (Task)links.GetMethod(action + "Async")!.Invoke(client, [.. callArguments, CancellationToken.None])!;
                await task;
                return string.Join(",", (string[])GeneratedResults.OfOneArm(GeneratedResults.ResultOf(task))!);
            });
            Uri? url = null;
            var fetched = await Describe(async () =>
            {
                url = (Uri)links.GetMethod(action + "Url")!.Invoke(client, urlArguments)!;
                using var plain = new HttpClient();
                using var request = new HttpRequestMessage(json is null ? HttpMethod.Get : HttpMethod.Post, url);
                if (json is not null)
                    request.Content = new StringContent(json, Encoding.UTF8, "application/json");
                using var response = await plain.SendAsync(request);
                return string.Join(",", System.Text.Json.JsonSerializer.Deserialize<string[]>(await response.Content.ReadAsStringAsync())!);
            });
            var same = recorder.Sent is null ? "nothing sent" : (recorder.Sent == url?.AbsoluteUri).ToString();
            lines.Add($"{name} | {(called == fetched ? "same" : $"{called} <> {fetched}")} | {fetched} | {same} | {url?.PathAndQuery}");
        }

        await Check("route", "Route", [7, "a b/c?d"]);
        await Check("catch-all", "Rest", ["x/y z/a#b"]);
        await Check("optional none", "Optional", [null]);
        await Check("optional", "Optional", ["p"]);
        await Check("query", "Query", ["t&u=v", 3, true, shade("Dark"), new DateTime(2024, 5, 1, 10, 0, 0, DateTimeKind.Utc), new DateOnly(2024, 5, 1), Guid.Parse("6f9619ff-8b86-d011-b42d-00cf4fc964ff")]);
        await Check("query none", "Query", [null, null, null, null, null, null, null]);
        await Check("collections", "Many", [new[] { 1, 2 }, Array(shade("Light"), shade("Dark"))]);
        await Check("needed", "Needed", [new List<int> { 4, 5 }]);
        await Check("needed empty", "Needed", [new List<int>()]);
        await Check("empty path value", "Route", [7, ""]);
        await Check("body", "Send", [3, "t"], [3, "t", Client.Value.Create("Note", "hi")], json: """{"text":"hi"}""");

        Assert.Equal(
            [
                "route | same | Route 7 a b%2Fc?d | True | /api/Links/7/a%20b%2Fc%3Fd",
                "catch-all | same | Rest x/y z/a#b | True | /api/Links/files/x/y%20z/a%23b",
                "optional none | same | Optional - | True | /api/Links/opt",
                "optional | same | Optional p | True | /api/Links/opt/p",
                "query | same | Query t&u=v 3 True Dark 2024-05-01T10:00:00.0000000Z 2024-05-01 6f9619ff-8b86-d011-b42d-00cf4fc964ff | True | /api/Links/query?text=t%26u%3Dv&count=3&flag=True&shade=Dark&at=2024-05-01T10%3A00%3A00.0000000Z&day=2024-05-01&key=6f9619ff-8b86-d011-b42d-00cf4fc964ff",
                "query none | same | Query - - - - - - - | True | /api/Links/query",
                "collections | same | Many 1,2 Light,Dark | True | /api/Links/many?ids=1&ids=2&shades=Light&shades=Dark",
                "needed | same | Needed 4,5 | True | /api/Links/needed?ids=4&ids=5",
                "needed empty | same | ArgumentException: The collection 'ids' must not be empty | nothing sent | ",
                "empty path value | same | ArgumentException: A path value must not be empty. (Parameter 'name') | nothing sent | ",
                "body | same | Send 3 t hi | True | /api/Links/3/notes?tag=t",
            ],
            lines);
    }

    [Fact(Timeout = 120_000)]
    public async Task A_Stream_Has_Its_Url_Only()
    {
        Assert.DoesNotContain("EventsAsync", Client.Value.Methods("LinksClient"));
        Assert.Contains("EventsUrl", Client.Value.UrlMethods("LinksClient"));

        await using var backend = await InlineBackend.HostAsync(InlineBackends.OperationUrls, listen: true);
        using var http = new HttpClient { BaseAddress = new Uri(backend.BaseUrl! + "/") };
        var links = Client.Value.Type("LinksClient");
        var url = (Uri)links.GetMethod("EventsUrl")!.Invoke(Activator.CreateInstance(links, http, null), ["news", 3])!;

        using var plain = new HttpClient();
        Assert.Equal("/api/Links/events/news?count=3", url.PathAndQuery);
        Assert.Equal("data: news 0\n\ndata: news 1\n\ndata: news 2\n\n", await plain.GetStringAsync(url));
    }

    [Fact]
    public void The_Url_Is_Absolute_Where_The_Client_Knows_Its_Base_Address()
    {
        var links = Client.Value.Type("LinksClient");
        string Url(object client) => ((Uri)links.GetMethod("RouteUrl")!.Invoke(client, [1, "a"])!) is var uri && uri.IsAbsoluteUri
            ? "absolute " + uri.AbsoluteUri
            : "relative " + uri.OriginalString;
        object Standalone(Uri? baseAddress) => Activator.CreateInstance(links, new HttpClient { BaseAddress = baseAddress }, null)!;
        // What the façade does (#89): a base address of its own where the HttpClient has none.
        object ThroughFacade(Uri? clientBase, Uri? facadeBase)
        {
            var requests = Activator.CreateInstance(Client.Value.Type("RestRequests"), (Action)(() => { }), facadeBase, null)!;
            return links.GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance).Single()
                .Invoke([new HttpClient { BaseAddress = clientBase }, new System.Text.Json.JsonSerializerOptions(), requests]);
        }

        Assert.Equal(
            [
                "absolute http://api.test/api/Links/1/a",
                "absolute http://api.test/v1/api/Links/1/a",
                "absolute http://api.test/api/Links/1/a",
                "relative api/Links/1/a",
                "absolute http://facade.test/api/Links/1/a",
                "absolute http://own.test/v2/api/Links/1/a",
                "absolute http://api.test/api/Links/1/a",
            ],
            [
                Url(Standalone(new Uri("http://api.test/"))),
                Url(Standalone(new Uri("http://api.test/v1/"))),
                // Without the trailing "/", "v1" is replaced, as HttpClient resolves it when it sends.
                Url(Standalone(new Uri("http://api.test/v1"))),
                Url(Standalone(null)),
                Url(ThroughFacade(null, new Uri("http://facade.test/"))),
                Url(ThroughFacade(new Uri("http://own.test/v2/"), null)),
                // A user name or a password is not part of what is requested, and not of the URL.
                Url(Standalone(new Uri("http://user:secret@api.test/"))),
            ]);
    }

    [Fact(Timeout = 60_000)]
    public async Task A_Base_Address_With_User_Info_Sends_Without_It()
    {
        // What HttpClient does with the user info of its base address: the request goes out
        // without it, so the URL the client gives has none either.
        await using var backend = await InlineBackend.HostAsync(InlineBackends.OperationUrls, listen: true);
        var recorder = new Recorder(new HttpClientHandler());
        var at = new UriBuilder(backend.BaseUrl!) { UserName = "user", Password = "secret", Path = "/" }.Uri;
        using var http = new HttpClient(recorder) { BaseAddress = at };
        var links = Client.Value.Type("LinksClient");
        var client = Activator.CreateInstance(links, http, null)!;

        var task = (Task)links.GetMethod("RouteAsync")!.Invoke(client, [1, "a", CancellationToken.None])!;
        await task;
        var url = (Uri)links.GetMethod("RouteUrl")!.Invoke(client, [1, "a"])!;

        Assert.Equal("", url.UserInfo);
        Assert.Null(recorder.Header);
        Assert.Equal(new Uri(backend.BaseUrl! + "/api/Links/1/a").AbsoluteUri, url.AbsoluteUri);
    }

    private static Array Array(params object[] values)
    {
        var array = System.Array.CreateInstance(values[0].GetType(), values.Length);
        for (var i = 0; i < values.Length; i++)
            array.SetValue(values[i], i);
        return array;
    }

    /// <summary>What a call or a request answered, or the exception it threw: its type and the first sentence of its message.</summary>
    private static async Task<string> Describe(Func<Task<string>> run)
    {
        try
        {
            return await run();
        }
        catch (Exception e)
        {
            while (e is TargetInvocationException { InnerException: { } inner })
                e = inner;
            var message = e.Message;
            var end = message.IndexOf(':', StringComparison.Ordinal);
            return $"{e.GetType().Name}: {(end > 0 ? message[..end] : message)}";
        }
    }

    private sealed class Recorder(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        public string? Sent { get; set; }

        public string? Header { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Sent = request.RequestUri!.AbsoluteUri;
            Header = request.Headers.Authorization?.ToString();
            return base.SendAsync(request, cancellationToken);
        }
    }
}
