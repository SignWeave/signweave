using System.Net.Http.Headers;
using System.Text;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #337: what ASP.NET Core does with a request without a body, asked of a hosted
/// <see cref="InlineBackends.OptionalBodies"/>. The rule of the extractor
/// (<c>NullabilityAnalyzer.IsOptionalBody</c>) and its tests rest on these answers.
/// </summary>
public sealed class OptionalBodyBindingTests
{
    /// <summary>Sends a POST without a body, or with a content of its own, and gives the status with the action's answer.</summary>
    private static async Task<string> PostAsync(InlineBackend backend, string url, HttpContent? content = null, string method = "POST")
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), url) { Content = content };
        using var response = await backend.Http.SendAsync(request);
        return response.IsSuccessStatusCode ? $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}" : $"{(int)response.StatusCode}";
    }

    [Theory]
    // Nullable, whatever the type.
    [InlineData("lanterns/1/poke", """200 ["none [no type] 1"]""")]
    [InlineData("lanterns/number", """200 ["none [no type]"]""")]
    [InlineData("lanterns/spot", """200 ["none [no type]"]""")]
    [InlineData("lanterns/glow", """200 ["none [no type]"]""")]
    [InlineData("lanterns/switch", """200 ["none [no type]"]""")]
    [InlineData("lanterns/text", """200 ["none [no type]"]""")]
    [InlineData("lanterns/list", """200 ["none [no type]"]""")]
    [InlineData("lanterns/any", """200 ["none [no type]"]""")]
    // A C# default is what the action gets, also for a type that is not nullable.
    [InlineData("lanterns/five", """200 ["5 [no type]"]""")]
    [InlineData("lanterns/forgiven", """200 ["none [no type]"]""")]
    // [BindRequired] asks for a key, and a body has none.
    [InlineData("lanterns/bound", """200 ["none [no type]"]""")]
    // EmptyBodyBehavior.Allow helps a value type, and no reference that is never null.
    [InlineData("lanterns/allowed-number", """200 ["0 [no type]"]""")]
    [InlineData("lanterns/allowed", "400")]
    [InlineData("lanterns/refused", "415")]
    [InlineData("lanterns/needed", "400")]
    [InlineData("lanterns/strict", "415")]
    [InlineData("lanterns/strict-number", "415")]
    [InlineData("lanterns/json-only", """200 ["none [no type]"]""")]
    // Without [ApiController] the action runs with an invalid model state, or not at all.
    [InlineData("plain/poke", """200 ["none [no type]"]""")]
    [InlineData("plain/strict", "415")]
    [InlineData("plain/needed", """200 ["none [no type] invalid"]""")]
    // A T? of a generic base is T itself for a value type (#477).
    [InlineData("of-int/maybe", "415")]
    [InlineData("of-int/exact", "415")]
    [InlineData("of-draft/maybe", """200 ["none [no type]"]""")]
    [InlineData("of-draft/exact", "415")]
    [InlineData("of-maybe-draft/exact", """200 ["none [no type]"]""")]
    // EmptyBodyBehavior of an overridden parameter is not read, [Required] is.
    [InlineData("overriding/refused", """200 ["none [no type]"]""")]
    [InlineData("overriding/allowed-number", "415")]
    [InlineData("overriding/needed", "400")]
    // Code without nullable annotations.
    [InlineData("old/poke", "415")]
    [InlineData("old/defaulted", """200 ["none [no type]"]""")]
    [InlineData("old/allowed", """200 ["none [no type]"]""")]
    [InlineData("old/number", """200 ["none [no type]"]""")]
    public async Task A_Request_Without_A_Body(string url, string expected)
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.OptionalBodies);

        Assert.Equal(expected, await PostAsync(backend, url));
    }

    [Theory]
    [InlineData("PUT", "lanterns/1", """200 ["none [no type] 1"]""")]
    [InlineData("PATCH", "lanterns/1", """200 ["none [no type] 1"]""")]
    [InlineData("DELETE", "lanterns/1", """200 ["none [no type] 1"]""")]
    [InlineData("GET", "lanterns/search", """200 ["none [no type]"]""")]
    public async Task On_Every_Method(string method, string url, string expected)
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.OptionalBodies);

        Assert.Equal(expected, await PostAsync(backend, url, method: method));
    }

    /// <summary>
    /// A JSON <c>null</c>, and a content type without a body, are the same to a nullable body. A
    /// value type with a default is refused for the first and gets its own default, not that of
    /// the parameter, for the second: so a client that has no body to send sends neither.
    /// </summary>
    [Theory]
    [InlineData("lanterns/1/poke", """200 ["none [application/json] 1"]""", """200 ["none [application/json] 1"]""")]
    [InlineData("lanterns/number", """200 ["none [application/json]"]""", """200 ["none [application/json]"]""")]
    [InlineData("lanterns/any", """200 ["none [application/json]"]""", """200 ["none [application/json]"]""")]
    [InlineData("lanterns/five", "400", """200 ["0 [application/json]"]""")]
    [InlineData("lanterns/strict", "400", "400")]
    public async Task A_Json_Null_And_A_Content_Type_Alone(string url, string withNull, string withType)
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.OptionalBodies);
        ByteArrayContent Json(string text) => new(Encoding.UTF8.GetBytes(text)) { Headers = { ContentType = new MediaTypeHeaderValue("application/json") } };

        Assert.Equal(withNull, await PostAsync(backend, url, Json("null")));
        Assert.Equal(withType, await PostAsync(backend, url, Json("")));
    }

    /// <summary>Of two actions on one route that <c>[Consumes]</c> tells apart, a request without a content type reaches neither, or the other one.</summary>
    [Fact]
    public async Task A_Route_That_Is_Told_Apart_By_The_Content_Type_Needs_One()
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.OptionalBodies);

        Assert.Equal("AmbiguousMatchException", await backend.SendAsync("POST", "lanterns/told-apart"));
        Assert.Equal("""200 ["none [application/json; charset=utf-8]"]""", await backend.SendAsync("POST", "lanterns/told-apart", "null"));
        Assert.Equal("""200 ["reset"]""", await backend.SendAsync("POST", "lanterns/fallback"));
        Assert.Equal("""200 ["none [application/json; charset=utf-8]"]""", await backend.SendAsync("POST", "lanterns/fallback", "null"));
    }

    /// <summary>
    /// The options of the application. <c>AllowEmptyInputInBodyModelBinding</c> opens what the
    /// source says nothing about; no option closes a nullable body.
    /// </summary>
    [Theory]
    [InlineData("lanterns/1/poke", """200 ["none [no type] 1"]""", """200 ["none [no type] 1"]""")]
    [InlineData("lanterns/strict", "400", "415")]
    [InlineData("lanterns/strict-number", """200 ["0 [no type]"]""", "415")]
    [InlineData("old/poke", """200 ["none [no type]"]""", "415")]
    public async Task With_The_Options_Of_The_Application(string url, string allowingEmptyInput, string withoutTheAutomatic400)
    {
        await using var allowing = await InlineBackend.HostAsync(
            InlineBackends.OptionalBodies, services => services.Configure<MvcOptions>(o => o.AllowEmptyInputInBodyModelBinding = true));
        await using var without = await InlineBackend.HostAsync(
            InlineBackends.OptionalBodies, services => services.Configure<ApiBehaviorOptions>(o => o.SuppressModelStateInvalidFilter = true));

        Assert.Equal(allowingEmptyInput, await PostAsync(allowing, url));
        Assert.Equal(withoutTheAutomatic400, await PostAsync(without, url));
    }
}
