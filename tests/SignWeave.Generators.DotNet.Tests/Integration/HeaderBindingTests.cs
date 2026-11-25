using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #240: what ASP.NET Core's model binding reads for a <c>[FromHeader]</c> parameter, asked of
/// a hosted <see cref="InlineBackends.Headers"/>. A header with several values is sent as
/// several header lines; one value with a comma is one line.
/// </summary>
public sealed class HeaderBindingTests
{
    private static async Task<string> SendAsync(string method, string url, params (string Name, string[] Values)[] headers)
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.Headers);
        using var request = new HttpRequestMessage(new HttpMethod(method), url);
        foreach (var (name, values) in headers)
            Assert.True(request.Headers.TryAddWithoutValidation(name, values));
        if (method != "GET")
            request.Content = new StringContent("""{"title":"t"}""", System.Text.Encoding.UTF8, "application/json");
        using var response = await backend.Http.SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();
        return response.IsSuccessStatusCode ? $"{(int)response.StatusCode} {body}" : ((int)response.StatusCode).ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    private static Task<string> GetAsync(string url, string name, params string[] values) => SendAsync("GET", url, (name, values));

    [Theory]
    // The explicit name, without regard to case; not the parameter's name.
    [InlineData("/api/h/named", "X-Tenant", "acme", "200 [\"Named acme\"]")]
    [InlineData("/api/h/named", "x-tenant", "acme", "200 [\"Named acme\"]")]
    [InlineData("/api/h/named", "tenant", "acme", "400")]
    // Without one, the parameter's name as it is written: no dashes are added.
    [InlineData("/api/h/own", "tenantId", "acme", "200 [\"Own acme\"]")]
    [InlineData("/api/h/own", "TENANTID", "acme", "200 [\"Own acme\"]")]
    [InlineData("/api/h/own", "Tenant-Id", "acme", "400")]
    public async Task The_Header_Is_The_Explicit_Name_Or_The_Parameters_Own(string url, string header, string value, string expected)
        => Assert.Equal(expected, await GetAsync(url, header, value));

    [Theory]
    [InlineData("/api/h/number", "n", "42", "200 [\"Number 42\"]")]
    [InlineData("/api/h/number", "n", "abc", "400")]
    [InlineData("/api/h/price", "price", "1.5", "200 [\"Price 1.5\"]")]
    [InlineData("/api/h/flag", "flag", "true", "200 [\"Flag True\"]")]
    [InlineData("/api/h/flag", "flag", "True", "200 [\"Flag True\"]")]
    [InlineData("/api/h/guid", "id", "0f8fad5b-d9cb-469f-a165-70867728950e", "200 [\"Id 0f8fad5b-d9cb-469f-a165-70867728950e\"]")]
    [InlineData("/api/h/date", "at", "2026-10-10T12:30:15.1234567Z", "200 [\"Date 2026-10-10T12:30:15.1234567Z\"]")]
    [InlineData("/api/h/offset", "at", "2026-10-10T12:30:15.1234567+02:00", "200 [\"Offset 2026-10-10T12:30:15.1234567+02:00\"]")]
    [InlineData("/api/h/day", "day", "2026-10-10", "200 [\"Day 2026-10-10\"]")]
    // An enum by its member name, in any case, and by its number.
    [InlineData("/api/h/level", "level", "High", "200 [\"Lvl High\"]")]
    [InlineData("/api/h/level", "level", "high", "200 [\"Lvl High\"]")]
    [InlineData("/api/h/level", "level", "1", "200 [\"Lvl High\"]")]
    [InlineData("/api/h/level", "level", "Top", "400")]
    // Bytes are one Base64 value, as in a query.
    [InlineData("/api/h/bytes", "data", "AQID", "200 [\"Bytes 1-2-3\"]")]
    public async Task A_Value_Is_Parsed_As_A_Query_Value_Is(string url, string header, string value, string expected)
        => Assert.Equal(expected, await GetAsync(url, header, value));

    [Fact]
    public async Task A_Header_That_Is_Absent()
    {
        // A text that may not be null is required; a number keeps its default.
        Assert.Equal("400", await SendAsync("GET", "/api/h/named"));
        Assert.Equal("400", await GetAsync("/api/h/named", "X-Tenant", ""));
        Assert.Equal("200 [\"Number 0\"]", await SendAsync("GET", "/api/h/number"));
        // Nullable, or with a default value: null, or the default.
        Assert.Equal("200 [\"Optional null null\"]", await SendAsync("GET", "/api/h/optional"));
        Assert.Equal("200 [\"Defaulted none 5\"]", await SendAsync("GET", "/api/h/defaulted"));
        Assert.Equal("200 [\"Optional acme 3\"]", await SendAsync("GET", "/api/h/optional", ("tenant", ["acme"]), ("n", ["3"])));
        // [BindRequired] demands it whatever the default.
        Assert.Equal("400", await SendAsync("GET", "/api/h/needed"));
        Assert.Equal("200 [\"Needed 2\"]", await GetAsync("/api/h/needed", "n", "2"));
        // Without [ApiController] nothing is answered automatically.
        Assert.Equal("200 [\"Named null False\"]", await SendAsync("GET", "/plain/h/named"));
    }

    [Theory]
    // Repeated header lines and one comma-separated line are read alike.
    [InlineData("/api/h/texts", "a;b", "200 [\"Texts a|b\"]")]
    [InlineData("/api/h/texts", "a, b", "200 [\"Texts a|b\"]")]
    [InlineData("/api/h/texts", "a,b", "200 [\"Texts a|b\"]")]
    [InlineData("/api/h/texts", "a, b;c", "200 [\"Texts a|b|c\"]")]
    // A quoted element keeps its comma, and loses its quotes.
    [InlineData("/api/h/texts", "\"a,b\", c", "200 [\"Texts a,b|c\"]")]
    [InlineData("/api/h/numbers", "1;2", "200 [\"Numbers 1|2\"]")]
    [InlineData("/api/h/numbers", "1, 2", "200 [\"Numbers 1|2\"]")]
    [InlineData("/api/h/numbers", "1, x", "400")]
    [InlineData("/api/h/levels", "High, 0", "200 [\"Levels High|Low\"]")]
    public async Task A_Collection_Is_Read_From_Repeated_Headers_And_From_One_Comma_Separated(string url, string lines, string expected)
        => Assert.Equal(expected, await GetAsync(url, url[(url.LastIndexOf('/') + 1)..] switch { "texts" => "tags", "numbers" => "ids", var other => other }, lines.Split(';')));

    [Theory]
    // Without a header a collection is empty, also a collection of numbers.
    [InlineData("/api/h/texts", null, "200 [\"Texts \"]")]
    [InlineData("/api/h/numbers", null, "200 [\"Numbers \"]")]
    // Quotes keep what is inside them together and are taken off: a comma, and space at the ends.
    [InlineData("/api/h/texts", "\" a \", c", "200 [\"Texts  a |c\"]")]
    [InlineData("/api/h/numbers", "\"1\", 2", "200 [\"Numbers 1|2\"]")]
    // An element that is empty is not read, quoted or not.
    [InlineData("/api/h/texts", "a, , b", "200 [\"Texts a|b\"]")]
    [InlineData("/api/h/texts", "a, \"\", b", "200 [\"Texts a|b\"]")]
    // An entity tag is a quoted element, and a weak one has W/ in front of the quotes: both are
    // one element each. The quotes of the first are taken off, those of the second stay.
    [InlineData("/api/h/texts", "\"a\", W/\"b\"", "200 [\"Texts a|W/\\\"b\\\"\"]")]
    [InlineData("/api/h/texts", "W/\"a,b\", c", "200 [\"Texts W/\\\"a,b\\\"|c\"]")]
    // A quote inside an element is not escaped by anything: it takes the rest of the line with it.
    [InlineData("/api/h/texts", "a\"b, c", "200 [\"Texts a\\\"b, c\"]")]
    public async Task What_A_Comma_Separated_Line_Can_Carry(string url, string? line, string expected)
        => Assert.Equal(expected, line is null ? await SendAsync("GET", url) : await GetAsync(url, url.EndsWith("texts", StringComparison.Ordinal) ? "tags" : "ids", line));

    [Fact]
    public async Task One_Value_Is_The_Whole_Line()
    {
        // A comma and a quote are text. Several lines are joined with a comma.
        Assert.Equal("200 [\"Named a, b\"]", await GetAsync("/api/h/named", "X-Tenant", "a, b"));
        Assert.Equal("200 [\"Named \\\"a\\\"\"]", await GetAsync("/api/h/named", "X-Tenant", "\"a\""));
        Assert.Equal("200 [\"Named a,b\"]", await GetAsync("/api/h/named", "X-Tenant", "a", "b"));
        // What is not a text has one line.
        Assert.Equal("400", await GetAsync("/api/h/number", "n", "1", "2"));
        // A type the backend parses itself gets the text.
        Assert.Equal("200 [\"Coded abc\"]", await GetAsync("/api/h/code", "code", "abc"));
        Assert.Equal("400", await GetAsync("/api/h/code", "code", "abcd"));
    }

    [Fact]
    public async Task An_Object_Under_FromHeader_Is_Read_From_The_Members_That_Name_A_Header_Themselves()
    {
        // Nothing is read for a member without [FromHeader], under any name.
        Assert.Equal("200 [\"Object null 0\"]", await SendAsync("GET", "/api/h/object", ("Id", ["x"]), ("Depth", ["2"]), ("trace", ["t"]), ("trace.Id", ["y"])));
        // A member with one is read from its header: the explicit name, else the property's.
        Assert.Equal("200 [\"Members x 2\"]", await SendAsync("GET", "/api/h/marked", ("X-Trace", ["x"]), ("Depth", ["2"])));
        Assert.Equal("200 [\"Members null 0\"]", await SendAsync("GET", "/api/h/marked"));
    }

    [Fact]
    public async Task A_Member_With_FromHeader_In_A_Query_Object_Or_A_Form_Is_Read_From_The_Header()
    {
        Assert.Equal("200 [\"List acme 2\"]", await SendAsync("GET", "/api/h/listing?Page=2&Tenant=q", ("X-Tenant", ["acme"])));
        Assert.Equal("200 [\"List null 2\"]", await SendAsync("GET", "/api/h/listing?Page=2&Tenant=q"));

        await using var backend = await InlineBackend.HostAsync(InlineBackends.Headers);
        using var form = new MultipartFormDataContent { { new StringContent("t"), "Title" }, { new StringContent("f"), "Tenant" } };
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/h/upload") { Content = form };
        request.Headers.TryAddWithoutValidation("X-Tenant", "acme");
        using var response = await backend.Http.SendAsync(request);
        Assert.Equal("[\"Send acme t\"]", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task ApiExplorer_Lists_A_Header_Under_Its_Name()
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.Headers);
        var described = backend.Describe(InlineBackend.Sources);

        Assert.Contains("GET api/h/named X-Tenant:Header", described);
        Assert.Contains("GET api/h/own tenantId:Header", described);
        Assert.Contains("POST api/h/place Idempotency-Key:Header draft:Body copies:Query", described);
        Assert.Contains("PUT api/h/mixed/{id} id:Path If-Match:Header draft:Body level:Header note:Query", described);
        // An object is one parameter there, whatever its members say.
        Assert.Contains("GET api/h/marked marked:Header", described);
        Assert.Contains("GET api/h/listing X-Tenant:Header Page:Query", described);
    }
}
