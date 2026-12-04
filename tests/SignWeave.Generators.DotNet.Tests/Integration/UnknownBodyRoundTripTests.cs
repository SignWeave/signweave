using System.Text.Json;
using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #267 for the .NET client: a success body nobody declares is handed out as <c>object?</c>,
/// read by its content type, and every response the client does not hand out is disposed. The
/// backend is <see cref="InlineBackends.UnknownBodies"/> on a local port; what it answers is
/// pinned by <see cref="UnknownBodyPremiseTests"/>.
/// </summary>
public sealed class UnknownBodyRoundTripTests
{
    private static readonly Lazy<InlineDotNetClient> Client = new(() => InlineDotNetClient.Generate(InlineBackends.UnknownBodies));

    [Fact]
    public void The_Placeholder_Case_Carries_The_Body_Untyped()
    {
        var client = Client.Value;

        // One arm: EnsureSuccess() gives the body itself, as for a typed single success arm.
        Assert.Equal("object?", client.Success("UnknownJsonResult"));
        Assert.Equal("object?", client.Success("UnknownCreatedResult"));
        // An error status with a value has the same untyped body.
        Assert.Contains("public sealed record BadRequest(object? Value) : UnknownRefusedResult(400);", client.RestClients);
        // A success status declared without a type keeps the untyped body (#321).
        Assert.Contains("public sealed record Created(object? Value) : UnknownMadeResult(201);", client.RestClients);
        Assert.Equal("object?", client.Success("UnknownTouchedResult"));
        // A status only the action knows, and never a body: no body.
        Assert.Equal("void", client.Success("UnknownStatusResult"));
    }

    [Theory]
    [InlineData("JsonAsync", """json {"id":1,"name":"one"}""")]
    [InlineData("TextAsync", "string plain")]
    [InlineData("EmptyTextAsync", "string ")]
    [InlineData("LatinAsync", "string Grüße")]
    [InlineData("FileAsync", "file report.pdf application/pdf 8 JVBERi0A/wo=")]
    [InlineData("OctetsAsync", "file - application/octet-stream 3 AQID")]
    // 204, and an empty 200: no body.
    [InlineData("NoneAsync", "null")]
    [InlineData("EmptyAsync", "null")]
    // The JSON null is a value, not the absence of one.
    [InlineData("NullAsync", "json null")]
    // JSON that does not parse on a success arm: as a typed success arm.
    [InlineData("BrokenAsync", "threw JsonException")]
    // A body without a Content-Type: the bytes, as a file.
    [InlineData("RawAsync", "file - - - AQID")]
    // An event stream is not read: the call returns.
    [InlineData("EventsAsync", "null")]
    // HEAD has no body, whatever its headers say.
    [InlineData("HeadAsync", "null")]
    [InlineData("ResultAsync", """json {"id":2,"name":"two"}""")]
    [InlineData("CreatedAsync", """json {"id":3,"name":"three"}""")]
    [InlineData("AcceptedAsync", """json {"id":4,"name":"four"}""")]
    // An error status with a value: the same reading.
    [InlineData("RefusedAsync", "BadRequest string no")]
    [InlineData("TakenAsync", "Conflict file - application/pdf - JVBERi0A/wo=")]
    // typeof(void) for 404: declared without a body, answered with one.
    [InlineData("MadeAsync", "NotFound", 0)]
    // A success status declared without a type: the untyped body (#321).
    [InlineData("MadeAsync", """Created json {"id":7,"name":"made"}""", 7)]
    [InlineData("TouchedAsync", """json {"id":5,"name":"touched"}""")]
    [InlineData("StatusAsync", "null")]
    // Headers without a Content-Type, then no byte: no body, not an empty file.
    [InlineData("StartedEmptyAsync", "null")]
    // Any text type is text.
    [InlineData("CsvAsync", "string a,b\n1,2\n")]
    [InlineData("HtmlAsync", "string <p>x</p>")]
    public async Task The_Client_Reads_An_Unknown_Body_By_Its_Content_Type_And_Disposes_What_It_Does_Not_Hand_Out(string method, string answer, int? id = null)
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.UnknownBodies, listen: true);
        var kept = new KeptResponses(new HttpClientHandler());
        using var http = new HttpClient(kept) { BaseAddress = new Uri(backend.BaseUrl!) };

        string shown;
        try
        {
            var call = Client.Value.ResultAsync(http, "UnknownClient", method, id is null ? [] : [id.Value]);
            var value = await call.WaitAsync(TimeSpan.FromSeconds(10));
            shown = await ShownAsync(value);
        }
        catch (Exception e) when (e is not TimeoutException)
        {
            var thrown = e is System.Reflection.TargetInvocationException { InnerException: { } inner } ? inner : e;
            // The reader's own subclass of JsonException is internal.
            shown = "threw " + (thrown is JsonException ? nameof(JsonException) : thrown.GetType().Name);
        }

        Assert.Equal(answer, shown);
        // Whatever the client does not hand out, it has disposed; a file it hands out was disposed by the test.
        Assert.True(kept.Response is { } response && await IsDisposedAsync(response), $"{method}: the response is not disposed");
    }

    [Fact(Timeout = 60_000)]
    public async Task A_File_Is_Handed_Out_Before_Its_Body_Has_Arrived()
    {
        // The first part comes at once, the rest after 30 seconds: the reader must not wait for it.
        await using var backend = await InlineBackend.HostAsync(InlineBackends.UnknownBodies, listen: true);
        using var http = new HttpClient { BaseAddress = new Uri(backend.BaseUrl!) };

        var value = await Client.Value.ResultAsync(http, "UnknownClient", "SlowAsync").WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal("FileResponse", value?.GetType().Name);
        // As for a typed file: the length the response gives, none for a body sent in chunks.
        Assert.Null(value!.GetType().GetProperty("Length")!.GetValue(value));
        await ((IAsyncDisposable)value).DisposeAsync();
    }

    [Theory(Timeout = 60_000)]
    // A body that never ends: on a declared error status, and on one in the catch-all case.
    [InlineData("EndlessAsync", 404)]
    [InlineData("EndlessAsync", 500)]
    [InlineData("EndlessTypedAsync", 404)]
    [InlineData("EndlessTypedAsync", 500)]
    public async Task The_Token_Cancels_A_Body_That_Is_Being_Read(string method, int code)
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.UnknownBodies, listen: true);
        using var http = new HttpClient { BaseAddress = new Uri(backend.BaseUrl!) };
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        var type = Client.Value.Type("UnknownClient");

        var call = (Task)type.GetMethod(method)!.Invoke(Activator.CreateInstance(type, http, null), [code, cancel.Token])!;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call.WaitAsync(TimeSpan.FromSeconds(10)));
    }

    /// <summary>The client as its modern targets (net8.0, net10.0) build it, where the token goes to the read itself.</summary>
    private static readonly Lazy<InlineDotNetClient> ModernClient = new(() => InlineDotNetClient.Generate(
        InlineBackends.UnknownBodies,
        symbols: ["NET", "NETCOREAPP", "NET5_0_OR_GREATER", "NET6_0_OR_GREATER", "NET7_0_OR_GREATER", "NET8_0_OR_GREATER"]));

    [Theory(Timeout = 60_000)]
    [InlineData("EndlessAsync", 404)]
    [InlineData("EndlessAsync", 500)]
    [InlineData("EndlessTypedAsync", 404)]
    [InlineData("EndlessTypedAsync", 500)]
    public async Task The_Token_Cancels_A_Body_That_Is_Being_Read_On_A_Modern_Target(string method, int code)
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.UnknownBodies, listen: true);
        using var http = new HttpClient { BaseAddress = new Uri(backend.BaseUrl!) };
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        var type = ModernClient.Value.Type("UnknownClient");

        var call = (Task)type.GetMethod(method)!.Invoke(Activator.CreateInstance(type, http, null), [code, cancel.Token])!;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call.WaitAsync(TimeSpan.FromSeconds(10)));
    }

    /// <summary>A value as the test describes it; a FileResponse is read and disposed.</summary>
    private static async Task<string> ShownAsync(object? value)
    {
        switch (value)
        {
            case null:
                return "null";
            case JsonElement json:
                return "json " + json.GetRawText();
            case string text:
                return "string " + text;
            case IAsyncDisposable file when value.GetType().Name == "FileResponse":
                var type = value.GetType();
                using (var content = new MemoryStream())
                {
                    await ((Stream)type.GetProperty("Content")!.GetValue(value)!).CopyToAsync(content);
                    var shown = $"file {type.GetProperty("FileName")!.GetValue(value) ?? "-"} {type.GetProperty("ContentType")!.GetValue(value) ?? "-"} "
                        + $"{type.GetProperty("Length")!.GetValue(value) ?? "-"} {Convert.ToBase64String(content.ToArray())}";
                    await file.DisposeAsync();
                    return shown;
                }
            default:
                // A case of a result: its name, and its value if it has one.
                return value.GetType().GetProperty("Value") is { } property
                    ? $"{value.GetType().Name} {await ShownAsync(property.GetValue(value))}"
                    : value.GetType().Name;
        }
    }

    private static async Task<bool> IsDisposedAsync(HttpResponseMessage response)
    {
        try
        {
            // A stream that is still open would never end.
            await response.Content.ReadAsByteArrayAsync().WaitAsync(TimeSpan.FromSeconds(2));
            return false;
        }
        catch (TimeoutException)
        {
            return false;
        }
        catch (ObjectDisposedException)
        {
            return true;
        }
    }

    /// <summary>Keeps the response the client got, to ask afterwards whether it was disposed.</summary>
    private sealed class KeptResponses(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        public HttpResponseMessage? Response { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Response = await base.SendAsync(request, cancellationToken);
    }
}

/// <summary>
/// #267: an error status whose value nobody declares, next to a global body of that status
/// (<see cref="InlineBackends.UnknownBesideGlobal"/>). The arm cannot tell the two apart; what
/// is not the global body's JSON is read as an untyped body is.
/// </summary>
public sealed class UnknownBesideGlobalRoundTripTests
{
    private static readonly Lazy<InlineDotNetClient> Client = new(() => InlineDotNetClient.Generate(InlineBackends.UnknownBesideGlobal));

    [Fact]
    public void The_Arm_Is_Untyped()
        => Assert.Contains("public sealed record BadRequest(object? Value) : RefusalsFileResult(400);", Client.Value.RestClients);

    [Theory]
    [InlineData("FileAsync", "file application/pdf JVBERgD/")]
    [InlineData("TextAsync", "string no")]
    [InlineData("ErrorAsync", """json {"code":"taken"}""")]
    public async Task Each_Body_Is_Read_By_Its_Content_Type(string method, string answer)
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.UnknownBesideGlobal, listen: true);
        using var http = new HttpClient { BaseAddress = new Uri(backend.BaseUrl!) };

        var result = await Client.Value.ResultAsync(http, "RefusalsClient", method);
        var value = result!.GetType().GetProperty("Value")!.GetValue(result);

        string shown;
        switch (value)
        {
            case JsonElement json:
                shown = "json " + json.GetRawText();
                break;
            case string text:
                shown = "string " + text;
                break;
            case IAsyncDisposable file:
                using (var content = new MemoryStream())
                {
                    await ((Stream)file.GetType().GetProperty("Content")!.GetValue(file)!).CopyToAsync(content);
                    shown = $"file {file.GetType().GetProperty("ContentType")!.GetValue(file)} {Convert.ToBase64String(content.ToArray())}";
                }
                await file.DisposeAsync();
                break;
            default:
                shown = value?.GetType().Name ?? "null";
                break;
        }
        Assert.Equal(answer, shown);
    }
}
