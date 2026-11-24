using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #214, the premise of ADR 0035: what a controller with <c>[ApiController]</c> answers with its
/// automatic 400, before the action runs. No generated client is involved: the requests are
/// written by hand, against a real MVC pipeline hosting <see cref="InlineBackends.ModelValidation"/>.
/// </summary>
public sealed class ModelValidationResponseTests
{
    [Theory]
    // ── Nothing a request could get wrong: no 400, whatever is sent. ──
    [InlineData("GET", "/api/none?x=1", null, "200 [\"None\"]")]
    [InlineData("GET", "/api/token", null, "200 [\"Token\"]")]
    [InlineData("GET", "/api/text", null, "200 [\"Text -\"]")]
    [InlineData("GET", "/api/text?q=", null, "200 [\"Text -\"]")]
    [InlineData("GET", "/api/defaulted", null, "200 [\"Defaulted x\"]")]
    [InlineData("GET", "/api/defaulted?q=", null, "200 [\"Defaulted x\"]")]
    [InlineData("GET", "/api/named/a", null, "200 [\"Named a\"]")]
    // A route constraint refuses the value before model binding sees it: 404.
    [InlineData("GET", "/api/typed/abc", null, "404")]
    [InlineData("GET", "/api/typed/99999999999", null, "404")]
    [InlineData("GET", "/api/texts", null, "200 [\"Texts 0\"]")]
    [InlineData("GET", "/api/texts?tags=", null, "200 [\"Texts 1\"]")]
    // ── A body: JSON that is malformed, of another shape, or missing. ──
    [InlineData("POST", "/api/body", "{", "400")]
    [InlineData("POST", "/api/body", """{"id":"x"}""", "400")]
    [InlineData("POST", "/api/body", "null", "400")]
    [InlineData("POST", "/api/body", "", "400")]
    [InlineData("POST", "/api/body", """{"id":7}""", "200 [\"Body 7\"]")]
    [InlineData("POST", "/api/optional-body", "{", "400")]
    [InlineData("POST", "/api/optional-body", "", "200 [\"OptionalBody -\"]")]
    // ── A value the framework converts from text. ──
    [InlineData("GET", "/api/number?n=abc", null, "400")]
    [InlineData("GET", "/api/number?n=1.5", null, "400")]
    [InlineData("GET", "/api/number", null, "200 [\"Number 0\"]")]
    [InlineData("GET", "/api/maybe?n=abc", null, "400")]
    [InlineData("GET", "/api/flag?on=maybe", null, "400")]
    [InlineData("GET", "/api/kind?kind=Three", null, "400")]
    [InlineData("GET", "/api/at/abc", null, "400")]
    [InlineData("GET", "/api/key/abc", null, "400")]
    // A constraint that lets more through than the parameter's type holds.
    [InlineData("GET", "/api/small/300", null, "400")]
    [InlineData("GET", "/api/numbers?ids=a", null, "400")]
    [InlineData("GET", "/api/parsed?even=3", null, "400")]
    [InlineData("GET", "/api/parsed?even=4", null, "200 [\"Parsed 4\"]")]
    // ── A text that has to be there: a string that may not be null. ──
    [InlineData("GET", "/api/needed", null, "400")]
    [InlineData("GET", "/api/needed?q=", null, "400")]
    [InlineData("GET", "/api/needed?q=a", null, "200 [\"Needed a\"]")]
    [InlineData("GET", "/api/needed-header", null, "400")]
    [InlineData("GET", "/api/rest", null, "400")]
    // Also one from the route: a blank is refused like a missing one.
    [InlineData("GET", "/api/named/%20", null, "400")]
    // ── A query object. ──
    [InlineData("GET", "/api/filter?Page=abc", null, "400")]
    [InlineData("GET", "/api/filter", null, "200 [\"Filtered 0\"]")]
    // ── A form. ──
    [InlineData("POST", "/api/upload", null, "400")]
    // ── A validation attribute, also on a text that may be null or comes from the route. ──
    [InlineData("GET", "/api/ranged?n=9", null, "400")]
    [InlineData("GET", "/api/short?q=abc", null, "400")]
    [InlineData("GET", "/api/short/abc", null, "400")]
    [InlineData("GET", "/api/bound", null, "400")]
    public async Task ApiController_Answers_What_Model_Binding_Refuses_With_400(string method, string url, string? body, string answer)
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.ModelValidation);
        Assert.Equal(answer, await SendAsync(backend, method, url, body));
    }

    [Fact]
    public async Task A_Header_That_Cannot_Be_Converted_Is_Answered_With_400()
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.ModelValidation);
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/header");
        request.Headers.Add("version", "abc");

        using var response = await backend.Http.SendAsync(request);

        Assert.Equal(400, (int)response.StatusCode);
    }

    [Theory]
    [InlineData("POST", "/api/body", "{")]
    [InlineData("GET", "/api/number?n=abc", null)]
    [InlineData("GET", "/api/needed", null)]
    public async Task The_400_Is_A_ValidationProblemDetails(string method, string url, string? body)
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.ModelValidation);
        using var request = new HttpRequestMessage(new HttpMethod(method), url);
        if (body is not null)
            request.Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");

        using var response = await backend.Http.SendAsync(request);

        Assert.Equal(400, (int)response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(400, problem.GetProperty("status").GetInt32());
        Assert.Equal(JsonValueKind.Object, problem.GetProperty("errors").ValueKind);
        Assert.All(problem.GetProperty("errors").EnumerateObject(), error => Assert.Equal(JsonValueKind.Array, error.Value.ValueKind));
    }

    [Theory]
    // Without [ApiController] the action runs with whatever model binding could make of the request.
    [InlineData("GET", "/plain/number?n=abc", null, "200 [\"Number 0\"]")]
    [InlineData("GET", "/plain/at/abc", null, "200 [\"At 0\"]")]
    [InlineData("GET", "/plain/ranged?n=9", null, "200 [\"Ranged 9\"]")]
    [InlineData("GET", "/plain/kind?kind=Three", null, "200 [\"OfKind One\"]")]
    public async Task Without_ApiController_Nothing_Is_Answered_Automatically(string method, string url, string? body, string answer)
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.ModelValidation);
        Assert.Equal(answer, await SendAsync(backend, method, url, body));
    }

    [Theory]
    [InlineData("GET", "/api/number?n=abc", null, "200 [\"Number 0\"]")]
    [InlineData("GET", "/api/ranged?n=9", null, "200 [\"Ranged 9\"]")]
    public async Task SuppressModelStateInvalidFilter_Turns_The_400_Off(string method, string url, string? body, string answer)
    {
        await using var backend = await InlineBackend.HostAsync(
            InlineBackends.ModelValidation,
            services => services.Configure<ApiBehaviorOptions>(options => options.SuppressModelStateInvalidFilter = true));
        Assert.Equal(answer, await SendAsync(backend, method, url, body));
    }

    [Fact]
    public async Task InvalidModelStateResponseFactory_Replaces_The_400()
    {
        await using var backend = await InlineBackend.HostAsync(
            InlineBackends.ModelValidation,
            services => services.Configure<ApiBehaviorOptions>(options =>
                options.InvalidModelStateResponseFactory = context => new ObjectResult(new[] { "refused" }) { StatusCode = 422 }));

        using var response = await backend.Http.GetAsync("/api/number?n=abc");

        Assert.Equal(422, (int)response.StatusCode);
        Assert.Equal("""["refused"]""", await response.Content.ReadAsStringAsync());
    }

    /// <summary><see cref="InlineBackend.SendAsync"/>, with an empty text as a JSON body without content.</summary>
    private static Task<string> SendAsync(InlineBackend backend, string method, string url, string? body)
        => url.EndsWith("/upload", StringComparison.Ordinal)
            ? UploadNothingAsync(backend, url)
            : backend.SendAsync(method, url, body);

    private static async Task<string> UploadNothingAsync(InlineBackend backend, string url)
    {
        using var form = new MultipartFormDataContent { { new StringContent("x"), "other" } };
        using var response = await backend.Http.PostAsync(url, form);
        return ((int)response.StatusCode).ToString(System.Globalization.CultureInfo.InvariantCulture);
    }
}
