using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #232, the premise: what a real ASP.NET Core writes for an action that answers a
/// <c>string</c> (<see cref="InlineBackends.TextResponses"/>): the status, the content type and
/// the exact body, for each form of the action and for what the request accepts. No generated
/// client is involved.
/// </summary>
public sealed class TextResponsePremiseTests
{
    private const string Text = "text/plain; charset=utf-8";
    private const string Json = "application/json; charset=utf-8";

    /// <summary>The status, the content type and the body, e.g. <c>200 text/plain; charset=utf-8 [plain]</c>.</summary>
    private static async Task<string> AnswerAsync(InlineBackend backend, string url, string? accept)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (accept is not null)
            request.Headers.TryAddWithoutValidation("Accept", accept);
        using var response = await backend.Http.SendAsync(request);
        return $"{(int)response.StatusCode} {response.Content.Headers.ContentType} [{await response.Content.ReadAsStringAsync()}]";
    }

    [Theory]
    // A string MVC hands to its output formatters: text, unless the request accepts JSON and
    // nothing else. With or without [ApiController].
    [InlineData("api/text/plain", "plain")]
    [InlineData("api/text/awaited", "awaited")]
    [InlineData("api/text/wrapped", "wrapped")]
    [InlineData("api/text/annotated", "annotated")]
    [InlineData("api/text/found/1", "found")]
    [InlineData("plain/text/plain", "plain")]
    [InlineData("plain/text/wrapped", "wrapped")]
    // Text that would parse as JSON is text all the same.
    [InlineData("api/text/digits", "123")]
    [InlineData("api/text/blank", "")]
    public async Task A_String_Result_Is_Text_Unless_The_Request_Accepts_Only_Json(string url, string value)
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.TextResponses);

        // HttpClient sends no Accept, fetch sends */*.
        Assert.Equal($"200 {Text} [{value}]", await AnswerAsync(backend, url, accept: null));
        Assert.Equal($"200 {Text} [{value}]", await AnswerAsync(backend, url, "*/*"));
        Assert.Equal($"200 {Text} [{value}]", await AnswerAsync(backend, url, "text/plain"));
        // A list with */* in it is no preference at all (MvcOptions.RespectBrowserAcceptHeader).
        Assert.Equal($"200 {Text} [{value}]", await AnswerAsync(backend, url, "application/json, text/plain, */*"));
        Assert.Equal($"200 {Json} [\"{value}\"]", await AnswerAsync(backend, url, "application/json"));
    }

    [Fact]
    public async Task Quotes_In_The_Text_Are_Escaped_Only_In_Json()
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.TextResponses);

        Assert.Equal($"200 {Text} [\"q\"]", await AnswerAsync(backend, "api/text/quoted", "*/*"));
        Assert.Equal($"200 {Json} [\"\\\"q\\\"\"]", await AnswerAsync(backend, "api/text/quoted", "application/json"));
    }

    [Theory]
    // A typed result writes JSON itself.
    [InlineData("api/text/typed", $"200 {Json} [\"typed\"]")]
    [InlineData("api/text/typed-digits", $"200 {Json} [\"123\"]")]
    [InlineData("api/text/union/1", $"200 {Json} [\"union\"]")]
    [InlineData("plain/text/typed", $"200 {Json} [\"typed\"]")]
    // [Produces] with a content type picks the formatter, on the action or on the controller.
    [InlineData("api/text/produces", $"200 {Json} [\"produces\"]")]
    [InlineData("api/json/plain", $"200 {Json} [\"plain\"]")]
    [InlineData("plain/text/produces", $"200 {Json} [\"produces\"]")]
    [InlineData("api/text/produces-text", $"200 {Text} [produces-text]")]
    // Content the action writes has the content type the action gives it.
    [InlineData("api/text/content", $"200 {Text} [content]")]
    [InlineData("api/text/content-json", "200 application/json [\"content-json\"]")]
    // null is no content for MVC, whatever [Produces] says, and an empty 200 for a typed result.
    [InlineData("api/text/nothing", "204  []")]
    [InlineData("api/text/nothing-wrapped", "204  []")]
    [InlineData("api/text/produces-nothing", "204  []")]
    [InlineData("api/json/nothing", "204  []")]
    [InlineData("plain/text/nothing", "204  []")]
    [InlineData("api/text/nothing-typed", "200  []")]
    // Anything but a string is JSON.
    [InlineData("api/text/item", $"200 {Json} [{{\"id\":1}}]")]
    public async Task Every_Other_Form_Is_Written_The_Same_Whatever_The_Request_Accepts(string url, string answer)
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.TextResponses);

        foreach (var accept in new[] { null, "*/*", "application/json", "text/plain" })
            Assert.Equal(answer, await AnswerAsync(backend, url, accept));
    }

    [Fact]
    public async Task Content_In_Another_Encoding_Names_Its_Charset()
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.TextResponses);

        using var response = await backend.Http.GetAsync("api/text/latin");

        Assert.Equal("text/plain; charset=iso-8859-1", response.Content.Headers.ContentType?.ToString());
        Assert.Equal(System.Text.Encoding.Latin1.GetBytes("gr\u00FC\u00DFe"), await response.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task A_String_In_An_Error_Result_Is_Negotiated_Like_Any_Other()
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.TextResponses);

        Assert.Equal($"400 {Text} [refused]", await AnswerAsync(backend, "api/text/refused", "*/*"));
        Assert.Equal($"400 {Json} [\"refused\"]", await AnswerAsync(backend, "api/text/refused", "application/json"));
    }
}
