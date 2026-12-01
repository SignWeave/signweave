using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #267: what a hosted backend answers for an action whose success body nobody declares, over
/// a real connection, so that the headers are those a client sees (<c>Content-Length</c>, a body
/// without a <c>Content-Type</c>, an event stream that never ends). The clients read these
/// answers by their content type (the round-trip tests).
/// </summary>
public sealed class UnknownBodyPremiseTests
{
    [Theory]
    [InlineData("GET", "/api/unknown/json", "200 application/json; charset=utf-8 length=- {\"id\":1,\"name\":\"one\"}")]
    // A string is text for a request that accepts anything (#232), and so is an empty one.
    [InlineData("GET", "/api/unknown/text", "200 text/plain; charset=utf-8 length=- plain")]
    [InlineData("GET", "/api/unknown/empty-text", "200 text/plain length=0 ")]
    [InlineData("GET", "/api/unknown/latin", "200 text/plain; charset=iso-8859-1 length=5 Grüße")]
    [InlineData("GET", "/api/unknown/pdf", "200 application/pdf length=8 attachment; filename=report.pdf; filename*=UTF-8''report.pdf JVBERi0A/wo=")]
    [InlineData("GET", "/api/unknown/octets", "200 application/octet-stream length=3 AQID")]
    // No body: 204, and an empty 200 with Content-Length 0 and no Content-Type.
    [InlineData("GET", "/api/unknown/none", "204 - length=- ")]
    [InlineData("GET", "/api/unknown/empty", "200 - length=0 ")]
    [InlineData("GET", "/api/unknown/null", "200 application/json length=4 null")]
    [InlineData("GET", "/api/unknown/broken", "200 application/json length=5 {oops")]
    // A body without a Content-Type: sent in chunks, without a length.
    [InlineData("GET", "/api/unknown/raw", "200 - length=- AQID")]
    // HEAD: the headers of the file, and no body.
    [InlineData("HEAD", "/api/unknown/head", "200 application/pdf length=8 attachment; filename=report.pdf; filename*=UTF-8''report.pdf ")]
    [InlineData("GET", "/api/unknown/result", "200 application/json; charset=utf-8 length=- {\"id\":2,\"name\":\"two\"}")]
    [InlineData("POST", "/api/unknown/created", "201 application/json; charset=utf-8 length=- {\"id\":3,\"name\":\"three\"}")]
    [InlineData("GET", "/api/unknown/accepted", "202 application/json; charset=utf-8 length=- {\"id\":4,\"name\":\"four\"}")]
    [InlineData("GET", "/api/unknown/refused", "400 text/plain; charset=utf-8 length=- no")]
    // An error status whose value is a file.
    [InlineData("GET", "/api/unknown/taken", "409 application/pdf length=- JVBERi0A/wo=")]
    // Declared without a body, answered with one.
    [InlineData("POST", "/api/unknown/made?id=0", "404 application/problem+json; charset=utf-8 length=- {status=404}")]
    [InlineData("POST", "/api/unknown/made?id=7", "201 application/json; charset=utf-8 length=- {\"id\":7,\"name\":\"made\"}")]
    [InlineData("POST", "/api/unknown/touched", "200 application/json; charset=utf-8 length=- {\"id\":5,\"name\":\"touched\"}")]
    public async Task The_Backend_Answers(string method, string url, string answer)
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.UnknownBodies, listen: true);

        using var request = new HttpRequestMessage(new HttpMethod(method), url);
        if (method == "POST")
            request.Content = new ByteArrayContent([]);
        using var response = await backend.Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        var headers = response.Content.Headers;
        // What the header says, before HttpClient counts the bytes it has read.
        var length = response.Content.Headers.TryGetValues("Content-Length", out var values) ? values.Single() : "-";
        var bytes = await response.Content.ReadAsByteArrayAsync();
        var type = headers.ContentType?.ToString() ?? "-";
        var body = headers.ContentType?.MediaType switch
        {
            "application/problem+json" => "{status=" + System.Text.Json.JsonDocument.Parse(bytes).RootElement.GetProperty("status").GetInt32() + "}",
            null or "application/pdf" or "application/octet-stream" => Convert.ToBase64String(bytes),
            _ => await response.Content.ReadAsStringAsync(),
        };
        var disposition = headers.ContentDisposition is { } d ? d + " " : "";

        Assert.Equal(answer, $"{(int)response.StatusCode} {type} length={length} {disposition}{body}");
    }

    [Fact(Timeout = 30_000)]
    public async Task An_Event_Stream_Never_Ends()
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.UnknownBodies, listen: true);

        using var response = await backend.Http.GetAsync("/api/unknown/events", HttpCompletionOption.ResponseHeadersRead);
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);
        using var body = await response.Content.ReadAsStreamAsync();
        var read = new byte[64];
        Assert.True(await body.ReadAsync(read) > 0);

        // A second later it is still sending.
        await Task.Delay(TimeSpan.FromSeconds(1));
        Assert.True(await body.ReadAsync(read) > 0);
    }
}
