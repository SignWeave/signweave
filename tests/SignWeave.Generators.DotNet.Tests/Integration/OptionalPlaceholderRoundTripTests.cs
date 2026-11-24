using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #177, ADR 0030: where a route matches without an optional or default-valued placeholder. The
/// first tests pin what ASP.NET Core matches for <see cref="InlineBackends.OptionalPlaceholders"/>
/// and which templates it accepts at all; the others hold the generated .NET client to it: a
/// placeholder behind a dot is left out with its dot, and a parameter the route needs is a
/// required one.
/// </summary>
public sealed class OptionalPlaceholderRoundTripTests : IAsyncLifetime
{
    private static readonly Lazy<InlineDotNetClient> Client = new(() => InlineDotNetClient.Generate(InlineBackends.OptionalPlaceholders));

    private InlineBackend _backend = null!;

    public async Task InitializeAsync() => _backend = await InlineBackend.HostAsync(InlineBackends.OptionalPlaceholders);

    public async Task DisposeAsync() => await _backend.DisposeAsync();

    [Theory]
    // {name}.{ext?}: without a value the dot goes too. The path with the dot matches nothing.
    [InlineData("/o/files/report.txt", "200 [\"File report txt\"]")]
    [InlineData("/o/files/report", "200 [\"File report -\"]")]
    [InlineData("/o/files/report.", "404")]
    // The last dot separates: what is before it is the first value.
    [InlineData("/o/files/a.b.txt", "200 [\"File a.b txt\"]")]
    [InlineData("/o/files/.txt", "200 [\"File .txt -\"]")]
    // Without the second value the first is its segment alone, and a dot segment is resolved.
    [InlineData("/o/files/..", "404")]
    [InlineData("/o/files/...", "200 [\"File . .\"]")]
    // Also where the segment is not the last one.
    [InlineData("/o/docs/a.md/meta", "200 [\"Meta a md\"]")]
    [InlineData("/o/docs/a/meta", "200 [\"Meta a -\"]")]
    [InlineData("/o/parts/a.b.c", "200 [\"Parts a b c\"]")]
    [InlineData("/o/parts/a.b", "200 [\"Parts a b -\"]")]
    [InlineData("/o/parts/a.b.", "404")]
    // A default value behind a dot does not make the placeholder one the route matches without.
    [InlineData("/o/typed/q.r", "200 [\"Typed q r\"]")]
    [InlineData("/o/typed/q", "404")]
    [InlineData("/o/typed/q.", "404")]
    // An optional or default-valued segment is matched without a value only at the end.
    [InlineData("/o/mid/a/tail", "200 [\"Mid a\"]")]
    [InlineData("/o/mid/tail", "404")]
    [InlineData("/o/mid//tail", "404")]
    [InlineData("/o/def/3/tail", "200 [\"Def 3\"]")]
    [InlineData("/o/def/tail", "404")]
    [InlineData("/o/two", "200 [\"Two - -\"]")]
    [InlineData("/o/two/a", "200 [\"Two a -\"]")]
    [InlineData("/o/two/a/b", "200 [\"Two a b\"]")]
    // There the route's default is the value, not the parameter's.
    [InlineData("/o/last", "200 [\"Last 7\"]")]
    [InlineData("/o/last/3", "200 [\"Last 3\"]")]
    // An optional placeholder for a parameter that is not optional: the framework accepts the
    // template; a value type gets its default, a string that may not be null is refused.
    [InlineData("/o/int", "200 [\"Int 0\"]")]
    [InlineData("/o/int/3", "200 [\"Int 3\"]")]
    [InlineData("/o/str", "400")]
    [InlineData("/o/str/3", "200 [\"Str 3\"]")]
    // A placeholder without a parameter of the action is matched like any other; the value
    // is in the route data. An optional one is matched without a value, a default has its own.
    [InlineData("/o/fmt/5", "200 [\"Fmt 5 -\"]")]
    [InlineData("/o/fmt/5.json", "200 [\"Fmt 5 json\"]")]
    [InlineData("/o/fmt/5.", "404")]
    [InlineData("/o/paged/5", "200 [\"Paged 5 -\"]")]
    [InlineData("/o/sized/5", "200 [\"Sized 5 10\"]")]
    [InlineData("/o/lang/en/hello", "200 [\"Lang en\"]")]
    [InlineData("/o/lang/hello", "404")]
    public async Task The_Framework_Matches_A_Route_Without_A_Placeholder_In_Two_Places(string url, string answer)
        => Assert.Equal(answer, await _backend.GetAsync(url));

    [Theory]
    // An optional placeholder shares its segment only behind a dot that follows a placeholder.
    [InlineData("{name}-{ext?}", "Only a period (.) can precede an optional parameter")]
    [InlineData("file.{ext?}", "Only a period (.) can precede an optional parameter")]
    [InlineData("x{a?}", "Only a period (.) can precede an optional parameter")]
    [InlineData("{name}..{ext?}", "Only a period (.) can precede an optional parameter")]
    // And only at the end of the segment.
    [InlineData("{a?}.{b}", "An optional parameter must be at the end of the segment")]
    [InlineData("{a?}{b}", "An optional parameter must be at the end of the segment")]
    // A catch-all placeholder shares its segment with nothing.
    [InlineData("{a}.{*rest}", "cannot contain a catch-all parameter")]
    public async Task The_Framework_Refuses_Other_Templates_With_An_Optional_Part_Of_A_Segment(string template, string reason)
    {
        var refused = await Assert.ThrowsAnyAsync<Exception>(() => InlineBackend.HostAsync($$"""
            using Microsoft.AspNetCore.Mvc;

            namespace Backend;

            [ApiController, Route("t")]
            public class ThingsController : ControllerBase
            {
                [HttpGet("{{template}}")] public string[] Get() => [];
            }
            """));

        Assert.Contains(reason, refused.Message);
    }

    [Fact]
    public void A_Parameter_The_Route_Needs_Is_Required_In_The_Signature()
    {
        var client = Client.Value;

        // Optional parameters are in brackets.
        Assert.Equal(["name", "[ext]"], client.Parameters("FilesClient", "FileAsync"));
        Assert.Equal(["name", "[ext]"], client.Parameters("FilesClient", "MetaAsync"));
        Assert.Equal(["a", "b", "[c]"], client.Parameters("FilesClient", "PartsAsync"));
        Assert.Equal(["[a]", "[b]"], client.Parameters("FilesClient", "TwoAsync"));
        Assert.Equal(["[x]"], client.Parameters("FilesClient", "LastAsync"));
        // The action lets the caller pass no value, the route does not.
        Assert.Equal(["name", "ext"], client.Parameters("FilesClient", "TypedAsync"));
        Assert.Equal(["x"], client.Parameters("FilesClient", "MidAsync"));
        Assert.Equal(["x"], client.Parameters("FilesClient", "DefAsync"));

        Assert.Contains("MidAsync(string? x, global::System.Threading.CancellationToken ct = default)", client.RestClients);
        Assert.Contains("DefAsync(int x, global::System.Threading.CancellationToken ct = default)", client.RestClients);
    }

    [Theory]
    [InlineData("FileAsync", "GET /o/files/report.txt → File report txt", "report", "txt")]
    // Without a value the dot is left out with it.
    [InlineData("FileAsync", "GET /o/files/report → File report -", "report", null)]
    [InlineData("FileAsync", "GET /o/files/report → File report -", "report", "")]
    [InlineData("MetaAsync", "GET /o/docs/a.md/meta → Meta a md", "a", "md")]
    [InlineData("MetaAsync", "GET /o/docs/a/meta → Meta a -", "a", null)]
    [InlineData("PartsAsync", "GET /o/parts/a.b → Parts a b -", "a", "b", null)]
    [InlineData("PartsAsync", "GET /o/parts/a.b.c → Parts a b c", "a", "b", "c")]
    [InlineData("TypedAsync", "GET /o/typed/q.r → Typed q r", "q", "r")]
    [InlineData("MidAsync", "GET /o/mid/a/tail → Mid a", "a")]
    [InlineData("DefAsync", "GET /o/def/3/tail → Def 3", 3)]
    [InlineData("TwoAsync", "GET /o/two → Two - -", null, null)]
    [InlineData("TwoAsync", "GET /o/two/a → Two a -", "a", null)]
    [InlineData("LastAsync", "GET /o/last → Last 7", null)]
    [InlineData("LastAsync", "GET /o/last/3 → Last 3", 3)]
    [InlineData("IntAsync", "GET /o/int/3 → Int 3", 3)]
    // A placeholder without a parameter that the route matches without is left out, the dot
    // or the slash before it too. It was sent as written: "/o/fmt/5.{format?}".
    [InlineData("FmtAsync", "GET /o/fmt/5 → Fmt 5 -", 5)]
    [InlineData("PagedAsync", "GET /o/paged/5 → Paged 5 -", 5)]
    [InlineData("SizedAsync", "GET /o/sized/5 → Sized 5 10", 5)]
    // One the route needs is still sent as written (ADR 0028), and SW2012 says so.
    [InlineData("LangAsync", "GET /o/lang/%7Bculture%7D/hello → Lang {culture}")]
    public async Task The_Client_Requests_A_Path_The_Route_Matches(string method, string expected, params object?[] arguments)
        // A single null in the test data arrives as no array at all.
        => Assert.Equal(expected, await Client.Value.CallAsync(_backend, "FilesClient", method, arguments ?? [null]));

    [Fact]
    public void A_Placeholder_The_Route_Needs_And_Nothing_Fills_Is_Reported()
    {
        var warning = Assert.Single(Client.Value.Diagnostics, d => d.Code == "SW2012");

        Assert.Equal("Files.Lang", warning.Subject);
        Assert.Equal(
            "Nothing fills the placeholder '{culture}' of the route 'o/lang/{culture}/hello': the action has no parameter for it, and the route does not match without it. "
            + "It is sent as written. Give the action a parameter of that name, or take the placeholder out of the template.",
            warning.Message);
    }

    [Theory]
    // Without the placeholder behind its dot the first value is its segment alone, so it must
    // not be a dot segment.
    [InlineData("FileAsync", "name", "..", null)]
    [InlineData("FileAsync", "name", ".", "txt")]
    [InlineData("FileAsync", "name", "", "txt")]
    // A value the route needs.
    [InlineData("TypedAsync", "ext", "q", null)]
    [InlineData("TypedAsync", "ext", "q", "")]
    [InlineData("MidAsync", "x", null)]
    [InlineData("MidAsync", "x", "")]
    public async Task The_Client_Refuses_A_Call_That_Would_Leave_The_Route(string method, string parameter, params object?[] arguments)
    {
        var refused = await Assert.ThrowsAnyAsync<ArgumentException>(() => Client.Value.CallAsync(_backend, "FilesClient", method, arguments ?? [null]));
        Assert.Equal(parameter, refused.ParamName);
    }
}
