using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #232 for the .NET client: an action that answers a <c>string</c> is read the way the server
/// wrote it, as text or as a JSON string, whichever the response's content type says. The
/// backend is <see cref="InlineBackends.TextResponses"/>; what it writes is pinned by
/// <see cref="TextResponsePremiseTests"/>. Every call is made twice: as the client sends it,
/// without <c>Accept</c>, and with <c>Accept: application/json</c>, where MVC answers the same
/// actions with JSON.
/// </summary>
public sealed class TextResponseRoundTripTests
{
    private static readonly Lazy<InlineDotNetClient> Client = new(() => InlineDotNetClient.Generate(InlineBackends.TextResponses));

    private static async Task<object?> CallAsync(InlineBackend backend, string? accept, string client, string method, params object?[] arguments)
    {
        using var http = new HttpClient(backend.CreateHandler()) { BaseAddress = new Uri("http://localhost/") };
        if (accept is not null)
            http.DefaultRequestHeaders.Add("Accept", accept);
        return await Client.Value.ResultAsync(http, client, method, arguments);
    }

    [Theory]
    // Text, or JSON when the request accepts nothing else.
    [InlineData("TextClient", "PlainAsync", "plain")]
    [InlineData("TextClient", "AwaitedAsync", "awaited")]
    [InlineData("TextClient", "WrappedAsync", "wrapped")]
    [InlineData("TextClient", "AnnotatedAsync", "annotated")]
    [InlineData("PlainTextClient", "PlainAsync", "plain")]
    [InlineData("PlainTextClient", "WrappedAsync", "wrapped")]
    // Text that is JSON as well stays what the action returned.
    [InlineData("TextClient", "DigitsAsync", "123")]
    [InlineData("TextClient", "QuotedAsync", "\"q\"")]
    [InlineData("TextClient", "BlankAsync", "")]
    // Always JSON.
    [InlineData("TextClient", "TypedAsync", "typed")]
    [InlineData("TextClient", "TypedDigitsAsync", "123")]
    [InlineData("TextClient", "ProducesAsync", "produces")]
    [InlineData("JsonTextClient", "PlainAsync", "plain")]
    [InlineData("PlainTextClient", "TypedAsync", "typed")]
    [InlineData("PlainTextClient", "ProducesAsync", "produces")]
    [InlineData("TextClient", "WrittenJsonAsync", "content-json")]
    // Always text.
    [InlineData("TextClient", "ProducesTextAsync", "produces-text")]
    [InlineData("TextClient", "WrittenAsync", "content")]
    // Text in the charset its content type names.
    [InlineData("TextClient", "LatinAsync", "gr\u00FC\u00DFe")]
    public async Task A_String_Is_Read_As_The_Server_Wrote_It(string client, string method, string value)
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.TextResponses);

        Assert.Equal(value, await CallAsync(backend, accept: null, client, method));
        Assert.Equal(value, await CallAsync(backend, "application/json", client, method));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("application/json")]
    public async Task A_String_In_A_Result_With_Several_Arms_Is_Read_The_Same_Way(string? accept)
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.TextResponses);

        // ActionResult<string>, which MVC negotiates, and Ok<string>, which is JSON.
        Assert.Equal("Ok { Value = found }", (await CallAsync(backend, accept, "TextClient", "FoundAsync", 1))!.ToString());
        Assert.Equal("Ok { Value = union }", (await CallAsync(backend, accept, "TextClient", "UnionAsync", 1))!.ToString());
        Assert.StartsWith("NotFound", (await CallAsync(backend, accept, "TextClient", "FoundAsync", 0))!.ToString());
        Assert.Equal("NotFound { }", (await CallAsync(backend, accept, "TextClient", "UnionAsync", 0))!.ToString());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("application/json")]
    public async Task A_String_In_An_Error_Arm_Is_Read_The_Same_Way(string? accept)
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.TextResponses);

        // BadRequest("refused") behind an annotation: text, or JSON when the request accepts nothing else.
        Assert.Equal("BadRequest { Value = refused }", (await CallAsync(backend, accept, "TextClient", "RefusedAsync"))!.ToString());
    }

    [Fact]
    public async Task Json_That_Is_No_String_Is_Refused()
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.TextResponses);

        await Assert.ThrowsAsync<System.Text.Json.JsonException>(() => CallAsync(backend, accept: null, "TextClient", "NoStringAsync"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("application/json")]
    public async Task Null_Arrives_As_Null(string? accept)
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.TextResponses);

        // MVC answers 204 for null and a typed result an empty 200: no body either way, and
        // the action's return type says that there may be none (#246).
        Assert.Null(await CallAsync(backend, accept, "TextClient", "NothingAsync"));
        Assert.Null(await CallAsync(backend, accept, "TextClient", "NothingWrappedAsync"));
        Assert.Null(await CallAsync(backend, accept, "TextClient", "NothingTypedAsync"));
        Assert.Null(await CallAsync(backend, accept, "JsonTextClient", "NothingAsync"));
        // The empty string is one.
        Assert.Equal("", await CallAsync(backend, accept, "TextClient", "BlankAsync"));
    }

    [Fact]
    public async Task A_Body_That_Is_No_String_Is_Parsed_As_Before()
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.TextResponses);

        // The source registers no JSON options, so the client reads the names as written and
        // not the server's "id"; that it gets an Item at all is the point here.
        Assert.StartsWith("Item {", (await CallAsync(backend, accept: null, "TextClient", "ItemAsync"))!.ToString());
    }

    [Fact]
    public async Task The_Client_Sends_No_Accept_Header()
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.TextResponses);

        Assert.Equal([""], (string[])(await CallAsync(backend, accept: null, "TextClient", "AcceptedAsync"))!);
    }
}
