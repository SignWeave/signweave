using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Formatters;
using Microsoft.Extensions.DependencyInjection;
using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #246, the premise: what a real ASP.NET Core writes when an action answers <c>null</c>
/// (<see cref="InlineBackends.NullResponses"/>), for each form of the action, and with MVC's
/// no-content formatter as it is, told to keep <c>null</c>, and removed. No generated client is
/// involved.
/// </summary>
public sealed class NullResponsePremiseTests
{
    /// <summary>How the backend's no-content formatter is set up.</summary>
    public enum NoContent
    {
        /// <summary>The framework's default: null is 204.</summary>
        Default,

        /// <summary><c>TreatNullValueAsNoContent = false</c>.</summary>
        KeepsNull,

        /// <summary>The formatter is removed.</summary>
        Removed,
    }

    internal static Action<IServiceCollection>? Configure(NoContent formatter) => formatter switch
    {
        NoContent.KeepsNull => services => services.Configure<MvcOptions>(
            o => o.OutputFormatters.OfType<HttpNoContentOutputFormatter>().Single().TreatNullValueAsNoContent = false),
        NoContent.Removed => services => services.Configure<MvcOptions>(o => o.OutputFormatters.RemoveType<HttpNoContentOutputFormatter>()),
        _ => null,
    };

    private const string Json = "application/json; charset=utf-8";
    private const string Text = "text/plain; charset=utf-8";

    /// <summary>The status, the content type and the body, e.g. <c>204  []</c>.</summary>
    private static async Task<string> AnswerAsync(InlineBackend backend, string url, string? accept = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (accept is not null)
            request.Headers.TryAddWithoutValidation("Accept", accept);
        using var response = await backend.Http.SendAsync(request);
        return $"{(int)response.StatusCode} {response.Content.Headers.ContentType} [{await response.Content.ReadAsStringAsync()}]";
    }

    public static TheoryData<string> ValuesOfMvc => new()
    {
        "api/maybe/plain/0", "api/maybe/awaited/0", "api/maybe/value-task/0", "api/maybe/wrapped/0", "api/maybe/awaited-wrapped/0",
        "api/maybe/annotated/0", "api/maybe/number/0", "api/maybe/list/0",
        // What the return type says about null changes nothing on the wire.
        "api/maybe/never/0", "api/oblivious/item/0",
    };

    [Theory]
    [MemberData(nameof(ValuesOfMvc))]
    public async Task A_Null_Mvc_Writes_Is_204_Or_The_Json_Null_Without_The_Formatter(string url)
    {
        await using (var backend = await InlineBackend.HostAsync(InlineBackends.NullResponses))
        {
            Assert.Equal("204  []", await AnswerAsync(backend, url));
            Assert.Equal("204  []", await AnswerAsync(backend, url, "application/json"));
        }

        foreach (var formatter in new[] { NoContent.KeepsNull, NoContent.Removed })
        {
            await using var backend = await InlineBackend.HostAsync(InlineBackends.NullResponses, Configure(formatter));

            Assert.Equal($"200 {Json} [null]", await AnswerAsync(backend, url));
            Assert.Equal($"200 {Json} [null]", await AnswerAsync(backend, url, "application/json"));
        }
    }

    [Theory]
    [InlineData("api/maybe/text/0")]
    [InlineData("api/maybe/never-text/0")]
    [InlineData("api/oblivious/text/0")]
    public async Task A_Null_String_Without_The_Formatter_Is_Written_Like_The_Empty_String(string url)
    {
        await using (var backend = await InlineBackend.HostAsync(InlineBackends.NullResponses))
            Assert.Equal("204  []", await AnswerAsync(backend, url));

        foreach (var formatter in new[] { NoContent.KeepsNull, NoContent.Removed })
        {
            await using var backend = await InlineBackend.HostAsync(InlineBackends.NullResponses, Configure(formatter));

            // The string formatter writes nothing for null: the same bytes as for "".
            Assert.Equal($"200 {Text} []", await AnswerAsync(backend, url));
            Assert.Equal($"200 {Text} []", await AnswerAsync(backend, "api/maybe/text/-1"));
            // As JSON the two differ.
            Assert.Equal($"200 {Json} [null]", await AnswerAsync(backend, url, "application/json"));
            Assert.Equal($"200 {Json} [\"\"]", await AnswerAsync(backend, "api/maybe/text/-1", "application/json"));
        }
    }

    [Theory]
    [InlineData(NoContent.Default)]
    [InlineData(NoContent.KeepsNull)]
    [InlineData(NoContent.Removed)]
    public async Task A_Typed_Result_Writes_An_Empty_200_For_Null_Whatever_The_Formatters_Are(NoContent formatter)
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.NullResponses, Configure(formatter));

        foreach (var url in new[] { "api/maybe/typed/0", "api/maybe/union/0", "api/maybe/typed-number/0", "api/maybe/typed-text/0", "api/maybe/never-union/0" })
        {
            Assert.Equal("200  []", await AnswerAsync(backend, url));
            Assert.Equal("200  []", await AnswerAsync(backend, url, "application/json"));
        }

        // The empty string of a typed result is JSON, and so not empty.
        Assert.Equal($"200 {Json} [\"\"]", await AnswerAsync(backend, "api/maybe/typed-text/-1"));
    }

    [Fact]
    public async Task The_Empty_String_Is_An_Empty_200_As_Text()
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.NullResponses);

        Assert.Equal($"200 {Text} []", await AnswerAsync(backend, "api/maybe/text/-1"));
        Assert.Equal($"200 {Text} []", await AnswerAsync(backend, "api/maybe/never-text/-1"));
        Assert.Equal($"200 {Json} [\"\"]", await AnswerAsync(backend, "api/maybe/text/-1", "application/json"));
    }
}
