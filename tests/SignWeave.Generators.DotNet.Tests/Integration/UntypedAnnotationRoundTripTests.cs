using System.Text.Json;
using SignWeave.Generators.DotNet.Tests.Fixtures;
using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #321 for the .NET client: a success annotation without a type on a result that declares no
/// body (<c>[ProducesResponseType(200)] IActionResult</c>) keeps the untyped body the action had
/// without it, as <c>object?</c> read by its content type. The backend is
/// <see cref="InlineBackends.UntypedAnnotations"/> on a local port.
/// </summary>
public sealed class UntypedAnnotationRoundTripTests
{
    private static readonly Lazy<InlineDotNetClient> Client = new(() => InlineDotNetClient.Generate(InlineBackends.UntypedAnnotations));

    [Theory]
    [InlineData("GET", "api/annotated/item", "200 application/json; charset=utf-8 {\"id\":1,\"name\":\"one\"}")]
    [InlineData("GET", "api/annotated/text", "200 text/plain; charset=utf-8 plain")]
    [InlineData("GET", "api/annotated/empty", "200 - ")]
    [InlineData("GET", "api/annotated/none", "204 - ")]
    [InlineData("POST", "api/annotated/accepted", "202 application/json; charset=utf-8 {\"id\":2,\"name\":\"two\"}")]
    [InlineData("POST", "api/annotated/created", "201 application/json; charset=utf-8 {\"id\":3,\"name\":\"three\"}")]
    [InlineData("POST", "api/annotated/either?mode=2", "202 - ")]
    [InlineData("POST", "api/annotated/either?mode=3", "200 - ")]
    [InlineData("GET", "api/annotated/void", "200 application/json; charset=utf-8 {\"id\":8,\"name\":\"eight\"}")]
    [InlineData("GET", "api/annotated/status", "200 - ")]
    [InlineData("GET", "api/annotated/gone", "204 - ")]
    public async Task The_Backend_Writes_What_The_Action_Returns_Whatever_The_Annotation_Says(string method, string url, string answer)
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.UntypedAnnotations, listen: true);
        using var http = new HttpClient { BaseAddress = new Uri(backend.BaseUrl!) };

        using var response = await http.SendAsync(new HttpRequestMessage(new HttpMethod(method), url));

        Assert.Equal(answer, $"{(int)response.StatusCode} {response.Content.Headers.ContentType?.ToString() ?? "-"} {await response.Content.ReadAsStringAsync()}");
    }

    [Fact]
    public void An_Untyped_Success_Annotation_Keeps_The_Untyped_Body()
    {
        var client = Client.Value;

        // One success arm: EnsureSuccess() gives the untyped body, as without the annotation.
        foreach (var result in new[] { "Item", "Text", "Empty", "Accept", "Create", "Result", "Class", "Find" })
            Assert.Equal("object?", client.Success($"Annotated{result}Result"));
        Assert.Contains("public sealed record Ok(object? Value) : AnnotatedItemResult(200);", client.RestClients);
        Assert.Contains("public sealed record Accepted(object? Value) : AnnotatedAcceptResult(202);", client.RestClients);
        Assert.Contains("public sealed record Created(object? Value) : AnnotatedCreateResult(201);", client.RestClients);
        // 200 and 202 carry the same body, untyped and optional: one EnsureSuccess() for both (#297).
        Assert.Contains("public sealed record Ok(object? Value) : AnnotatedEitherResult(200);", client.RestClients);
        Assert.Contains("public sealed record Accepted(object? Value) : AnnotatedEitherResult(202);", client.RestClients);
        Assert.Equal("object?", client.Success("AnnotatedEitherResult"));
        // 200 with the untyped body next to 204 without one: EnsureSuccess() returns object?, null
        // for the 204 (the owner's decision for #321).
        Assert.Contains("public sealed record Ok(object? Value) : AnnotatedMaybeResult(200);", client.RestClients);
        Assert.Contains("public sealed record NoContent() : AnnotatedMaybeResult(204);", client.RestClients);
        Assert.Equal("object?", client.Success("AnnotatedMaybeResult"));
        Assert.Contains("and null for the <see cref=\"NoContent\"/> arm, a status without a body. Which of them arrived is not returned: switch on the arm to tell the statuses apart.", client.Result("AnnotatedMaybeResult"));
        // 204, typeof(void) and a status code alone have no body, as before.
        Assert.Equal("void", client.Success("AnnotatedNoneResult"));
        Assert.Equal("void", client.Success("AnnotatedVoidResult"));
        Assert.Equal("void", client.Success("AnnotatedStatusResult"));
    }

    [Theory]
    [InlineData("ItemAsync", """Ok json {"id":1,"name":"one"} | json {"id":1,"name":"one"}""")]
    [InlineData("TextAsync", "Ok string plain | string plain")]
    // Ok() without a value: no body.
    [InlineData("EmptyAsync", "Ok null | null")]
    [InlineData("NoneAsync", "NoContent | void")]
    [InlineData("AcceptAsync", """Accepted json {"id":2,"name":"two"} | json {"id":2,"name":"two"}""")]
    [InlineData("CreateAsync", """Created json {"id":3,"name":"three"} | json {"id":3,"name":"three"}""")]
    [InlineData("ResultAsync", """Ok json {"id":4,"name":"four"} | json {"id":4,"name":"four"}""")]
    [InlineData("ClassAsync", """Ok json {"id":5,"name":"five"} | json {"id":5,"name":"five"}""")]
    [InlineData("EitherAsync", """Ok json {"id":6,"name":"six"} | json {"id":6,"name":"six"}""", 0)]
    [InlineData("EitherAsync", """Accepted json {"id":7,"name":"seven"} | json {"id":7,"name":"seven"}""", 1)]
    // Accepted() and Ok() without a value: the case, without a body.
    [InlineData("EitherAsync", "Accepted null | null", 2)]
    [InlineData("EitherAsync", "Ok null | null", 3)]
    [InlineData("MaybeAsync", "NoContent | null", 0)]
    [InlineData("MaybeAsync", """Ok json {"id":9,"name":"maybe"} | json {"id":9,"name":"maybe"}""", 9)]
    [InlineData("FindAsync", "NotFound ProblemDetails | threw ApiException", 0)]
    [InlineData("FindAsync", """Ok json {"id":9,"name":"found"} | json {"id":9,"name":"found"}""", 9)]
    // typeof(void) says there is no body: the body is let go of, as before.
    [InlineData("VoidAsync", "Ok | void")]
    [InlineData("StatusAsync", "Ok | void")]
    // A 204 that only 200 is declared for: a response the client does not expect.
    [InlineData("GoneAsync", "Unexpected | threw ApiException")]
    public async Task The_Client_Reads_The_Body_Under_The_Declared_Status(string method, string answer, int? argument = null)
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.UntypedAnnotations, listen: true);
        using var http = new HttpClient { BaseAddress = new Uri(backend.BaseUrl!) };
        var type = Client.Value.Type("AnnotatedClient");

        var task = (Task)type.GetMethod(method)!.Invoke(Activator.CreateInstance(type, http, null), [.. argument is null ? Array.Empty<object>() : [argument.Value], CancellationToken.None])!;
        await task;
        var result = task.GetType().GetProperty("Result")!.GetValue(task)!;

        // The case and its value, and what EnsureSuccess() gives: "-" where the result has none.
        string ensured;
        var ensureSuccess = result.GetType().BaseType!.GetMethod("EnsureSuccess", Type.EmptyTypes);
        try
        {
            ensured = ensureSuccess is null ? "-"
                : ensureSuccess.ReturnType == typeof(void) ? Void(ensureSuccess.Invoke(result, null))
                : Shown(ensureSuccess.Invoke(result, null));
        }
        catch (System.Reflection.TargetInvocationException e) when (e.InnerException is not null)
        {
            ensured = "threw " + e.InnerException.GetType().Name;
        }
        Assert.Equal(answer, $"{Shown(result)} | {ensured}");
    }

    private static string Void(object? _) => "void";

    /// <summary>Calls a method of <c>BodiesClient</c> and returns what <c>EnsureSuccess()</c> gives.</summary>
    private static async Task<object?> EnsureSuccessAsync(HttpClient http, string method, params object[] arguments)
    {
        var type = Client.Value.Type("BodiesClient");
        var task = (Task)type.GetMethod(method)!.Invoke(Activator.CreateInstance(type, http, null), [.. arguments, CancellationToken.None])!;
        await task;
        var result = task.GetType().GetProperty("Result")!.GetValue(task)!;
        try
        {
            return result.GetType().BaseType!.GetMethod("EnsureSuccess", Type.EmptyTypes)!.Invoke(result, null);
        }
        catch (System.Reflection.TargetInvocationException e) when (e.InnerException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerException).Throw();
            throw;
        }
    }

    [Theory]
    [InlineData("HeadAsync", "null")]
    [InlineData("Problem200Async", """json {"title":"fine","status":200}""")]
    [InlineData("EmptyJsonAsync", "null")]
    // JSON that does not parse on a success arm throws, as without the annotation (#267).
    [InlineData("BrokenAsync", "threw JsonException")]
    [InlineData("PlainBrokenAsync", "threw JsonException")]
    public async Task The_Untyped_Body_Under_An_Annotation_Is_Read_As_Without_One(string method, string answer)
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.UntypedAnnotations, listen: true);
        using var http = new HttpClient { BaseAddress = new Uri(backend.BaseUrl!) };

        string shown;
        try
        {
            shown = Shown(await EnsureSuccessAsync(http, method));
        }
        catch (JsonException)
        {
            // The reader's own subclass of JsonException is internal.
            shown = "threw JsonException";
        }

        Assert.Equal(answer, shown);
    }

    [Theory]
    // A file is the caller's, with the annotation as without it (#267): it holds its connection
    // until it is disposed. Disposed, five calls on a pool of two connections all return.
    [InlineData("FileAsync")]
    [InlineData("PlainFileAsync")]
    public async Task A_File_Is_Handed_Out_And_Disposing_It_Frees_The_Connection(string method)
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.UntypedAnnotations, listen: true);
        using var http = new HttpClient(new SocketsHttpHandler { MaxConnectionsPerServer = 2 }) { BaseAddress = new Uri(backend.BaseUrl!) };

        for (var i = 0; i < 5; i++)
        {
            var value = await EnsureSuccessAsync(http, method).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal("FileResponse", value?.GetType().Name);
            Assert.Equal("a.pdf", value!.GetType().GetProperty("FileName")!.GetValue(value));
            await ((IAsyncDisposable)value).DisposeAsync();
        }
    }

    [Theory]
    [InlineData("FileAsync")]
    [InlineData("PlainFileAsync")]
    public async Task A_File_Nobody_Disposes_Holds_Its_Connection(string method)
    {
        // A call made only for its effect keeps the response open: on a pool of two connections
        // the third call waits for a connection that never comes back.
        await using var backend = await InlineBackend.HostAsync(InlineBackends.UntypedAnnotations, listen: true);
        using var http = new HttpClient(new SocketsHttpHandler { MaxConnectionsPerServer = 2 }) { BaseAddress = new Uri(backend.BaseUrl!) };

        var kept = new List<object?> { await EnsureSuccessAsync(http, method), await EnsureSuccessAsync(http, method) };

        await Assert.ThrowsAsync<TimeoutException>(() => EnsureSuccessAsync(http, method).WaitAsync(TimeSpan.FromSeconds(2)));
        foreach (var value in kept)
            await ((IAsyncDisposable)value!).DisposeAsync();
    }

    [Fact(Timeout = 60_000)]
    public async Task A_Body_That_Never_Ends_Returns_At_Once()
    {
        // Without a body in the arm, the client read a response that never ends until
        // HttpClient.Timeout (100 seconds). With the untyped body it returns at once: an event
        // stream is not read and let go of, another body is a file handed out unread.
        await using var backend = await InlineBackend.HostAsync(InlineBackends.UntypedAnnotations, listen: true);
        using var http = new HttpClient { BaseAddress = new Uri(backend.BaseUrl!) };

        Assert.Null(await EnsureSuccessAsync(http, "EventsAsync").WaitAsync(TimeSpan.FromSeconds(10)));
        var file = await EnsureSuccessAsync(http, "EndlessAsync").WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("FileResponse", file?.GetType().Name);
        await ((IAsyncDisposable)file!).DisposeAsync();
    }

    [Theory]
    // An untyped 200 beside a 204 (the owner's decision for #321): EnsureSuccess() returns the
    // 200's body, null where it has none, null for the 204, and throws for every other status.
    [InlineData(0, """json {"id":1,"name":"one"}""")]
    [InlineData(1, "null")]
    [InlineData(2, "null")]
    [InlineData(3, "threw ApiException 404")]
    public async Task EnsureSuccess_Of_An_Untyped_Body_Beside_A_204_Returns_The_Body_Or_Null(int mode, string answer)
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.UntypedAnnotations, listen: true);
        using var http = new HttpClient { BaseAddress = new Uri(backend.BaseUrl!) };

        string shown;
        try
        {
            shown = Shown(await EnsureSuccessAsync(http, "SomeAsync", mode));
        }
        catch (HttpRequestException e)
        {
            shown = $"threw {e.GetType().Name} {e.GetType().GetProperty("Status")!.GetValue(e)}";
        }

        Assert.Equal(answer, shown);
    }

    [Fact]
    public async Task EnsureSuccess_Of_An_Untyped_Body_Beside_A_204_Hands_Out_A_File()
    {
        // A file under the 200 is the caller's, who disposes it.
        await using var backend = await InlineBackend.HostAsync(InlineBackends.UntypedAnnotations, listen: true);
        using var http = new HttpClient(new SocketsHttpHandler { MaxConnectionsPerServer = 1 }) { BaseAddress = new Uri(backend.BaseUrl!) };

        for (var i = 0; i < 3; i++)
        {
            var file = await EnsureSuccessAsync(http, "SomeAsync", 4).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal("FileResponse", file?.GetType().Name);
            Assert.Equal("a.pdf", file!.GetType().GetProperty("FileName")!.GetValue(file));
            await ((IAsyncDisposable)file).DisposeAsync();
        }
    }

    [Fact]
    public void A_Call_Written_For_The_Void_EnsureSuccess_Still_Compiles()
    {
        // Before #321, (200) and (204) on IActionResult had void EnsureSuccess(): a call that
        // ignores the result keeps compiling, on the result and on the task.
        Assert.Empty(GeneratedCodeCompiler.Problems(Client.Value.RestFiles().Append(new EmittedFile("Consumer.cs", """
            using System.Threading.Tasks;
            using Backend.Client;
            using Backend.Client.Rest;

            namespace Consumer;

            public static class Calls
            {
                public static async Task OnTheTaskAsync(BodiesClient client) => await client.SomeAsync(2).EnsureSuccess();

                public static async Task OnTheResultAsync(BodiesClient client)
                {
                    var result = await client.SomeAsync(2);
                    result.EnsureSuccess();
                }

                public static async Task MaybeAsync(AnnotatedClient client)
                {
                    await client.MaybeAsync(0).EnsureSuccess();
                }
            }
            """))));
    }

    private static string Shown(object? value) => value switch
    {
        null => "null",
        JsonElement json => "json " + json.GetRawText(),
        string text => "string " + text,
        // A case of a result: its name, and its value if it has one.
        _ => value.GetType().GetProperty("Value") is { } property
            ? $"{value.GetType().Name} {Shown(property.GetValue(value))}"
            : value.GetType().Name,
    };
}
