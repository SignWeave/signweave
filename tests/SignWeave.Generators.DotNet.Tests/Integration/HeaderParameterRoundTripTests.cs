using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #240: a <c>[FromHeader]</c> parameter is a parameter of the generated .NET method and is
/// sent as that header, written as model binding reads it. The backend is
/// <see cref="InlineBackends.Headers"/>; what the framework reads is pinned by
/// <see cref="HeaderBindingTests"/>.
/// </summary>
public sealed class HeaderParameterRoundTripTests
{
    private static readonly Lazy<InlineDotNetClient> Client = new(() => InlineDotNetClient.Generate(InlineBackends.Headers));

    [Fact]
    public void A_Header_Parameter_Follows_The_Parameters_That_Were_There()
    {
        var client = Client.Value;

        Assert.Equal(["tenant"], client.Parameters("HeadClient", "NamedAsync"));
        // Required: behind the body. Optional: behind the optional query parameters.
        Assert.Equal(["body", "key", "[copies]"], client.Parameters("HeadClient", "PlaceAsync"));
        Assert.Equal(["id", "body", "etag", "[note]", "[level]"], client.Parameters("HeadClient", "MixedAsync"));
        Assert.Equal(["[tenant]", "[n]"], client.Parameters("HeadClient", "DefaultedAsync"));
    }

    public static TheoryData<string, object?[], string> Calls() => new()
    {
        { "NamedAsync", ["acme"], "GET /api/h/named [X-Tenant: acme] → Named acme" },
        { "OwnAsync", ["acme"], "GET /api/h/own [tenantId: acme] → Own acme" },
        { "NumberAsync", [42], "GET /api/h/number [n: 42] → Number 42" },
        { "PriceAsync", [1.5m], "GET /api/h/price [price: 1.5] → Price 1.5" },
        { "FlagAsync", [true], "GET /api/h/flag [flag: True] → Flag True" },
        { "IdAsync", [Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e")], "GET /api/h/guid [id: 0f8fad5b-d9cb-469f-a165-70867728950e] → Id 0f8fad5b-d9cb-469f-a165-70867728950e" },
        {
            "DateAsync", [new DateTime(2026, 10, 10, 12, 30, 15, DateTimeKind.Utc).AddTicks(1234567)],
            "GET /api/h/date [at: 2026-10-10T12:30:15.1234567Z] → Date 2026-10-10T12:30:15.1234567Z"
        },
        {
            "OffsetAsync", [new DateTimeOffset(2026, 10, 10, 12, 30, 15, TimeSpan.FromHours(2))],
            "GET /api/h/offset [at: 2026-10-10T12:30:15.0000000+02:00] → Offset 2026-10-10T12:30:15.0000000+02:00"
        },
        { "DayAsync", [new DateOnly(2026, 10, 10)], "GET /api/h/day [day: 2026-10-10] → Day 2026-10-10" },
        { "BytesAsync", [new byte[] { 1, 2, 3 }], "GET /api/h/bytes [data: AQID] → Bytes 1-2-3" },
        { "CodedAsync", ["abc"], "GET /api/h/code [code: abc] → Coded abc" },
        // A header without a value is not sent.
        { "OptionalAsync", [null, null], "GET /api/h/optional → Optional null null" },
        { "OptionalAsync", ["acme", 3], "GET /api/h/optional [tenant: acme] [n: 3] → Optional acme 3" },
        { "DefaultedAsync", [null, null], "GET /api/h/defaulted → Defaulted none 5" },
        { "DefaultedAsync", ["acme", 7], "GET /api/h/defaulted [tenant: acme] [n: 7] → Defaulted acme 7" },
        // A collection is one comma-separated line; quotes keep a comma and outer space in an element.
        { "TextsAsync", [new[] { "a", "b,c", " d " }], "GET /api/h/texts [tags: a, \"b,c\", \" d \"] → Texts a|b,c| d " },
        { "TextsAsync", [Array.Empty<string>()], "GET /api/h/texts → Texts " },
        { "NumbersAsync", [new[] { 1, 2 }], "GET /api/h/numbers [ids: 1, 2] → Numbers 1|2" },
        { "NeededAsync", [2], "GET /api/h/needed [n: 2] → Needed 2" },
    };

    [Theory]
    [MemberData(nameof(Calls))]
    public async Task The_Client_Sends_The_Header_The_Binder_Reads(string method, object?[] arguments, string expected)
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.Headers);

        Assert.Equal(expected, await Client.Value.CallAsync(backend, "HeadClient", method, arguments));
    }

    [Fact]
    public async Task An_Enum_Is_Sent_By_Its_Member_Name_And_A_Header_Goes_With_A_Body()
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.Headers);
        var client = Client.Value;
        var high = client.Value("Level", "High");
        var levels = Array.CreateInstance(client.Type("Level"), 2);
        levels.SetValue(high, 0);
        levels.SetValue(client.Value("Level", "Low"), 1);

        Assert.Equal("GET /api/h/level [level: High] → Lvl High", await client.CallAsync(backend, "HeadClient", "LvlAsync", high));
        Assert.Equal("GET /api/h/levels [levels: High, Low] → Levels High|Low", await client.CallAsync(backend, "HeadClient", "LevelsAsync", levels));
        Assert.Equal(
            "POST /api/h/place?copies=2 [Idempotency-Key: k1] → Place k1 t 2",
            await client.CallAsync(backend, "HeadClient", "PlaceAsync", client.Create("Draft", "t"), "k1", 2));
        Assert.Equal(
            "PUT /api/h/mixed/4?note=n [If-Match: \"v1\"] [level: High] → Mixed 4 \"v1\" t High n",
            await client.CallAsync(backend, "HeadClient", "MixedAsync", 4, client.Create("Draft", "t"), "\"v1\"", "n", high));
        Assert.Equal(
            "PUT /api/h/mixed/4 → Mixed 4 null t Low null",
            await client.CallAsync(backend, "HeadClient", "MixedAsync", 4, client.Create("Draft", "t"), null, null, null));
    }

    [Theory]
    [InlineData("NamedAsync", "a\nb", "tenant")]
    [InlineData("NamedAsync", "a\rb", "tenant")]
    [InlineData("NamedAsync", "a\0b", "tenant")]
    [InlineData("NamedAsync", "grün", "tenant")]
    public async Task A_Value_No_Header_Carries_Is_Refused_Before_The_Request(string method, string value, string parameter)
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.Headers);

        var refused = await Assert.ThrowsAsync<ArgumentException>(() => Client.Value.CallAsync(backend, "HeadClient", method, value));

        Assert.Equal(parameter, refused.ParamName);
    }

    [Fact]
    public async Task A_Header_The_Client_Sets_Itself_And_A_Name_That_Is_None_Are_No_Parameters()
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.Headers);
        var client = Client.Value;

        // A content header is no header of an HttpClient request, and "X Bad" is no header name.
        Assert.Equal([], client.Parameters("HeadClient", "LengthAsync"));
        Assert.Equal(["body"], client.Parameters("HeadClient", "TypedAsync"));
        Assert.Equal("GET /api/h/length → Length null null", await client.CallAsync(backend, "HeadClient", "LengthAsync"));
        // The content type the action reads is the one the client sends with its body.
        Assert.Equal("POST /api/h/typed → Typed application/json t", await client.CallAsync(backend, "HeadClient", "TypedAsync", client.Create("Draft", "t")));
        Assert.Equal(
            [
                "Head.Length: 'bad' is read from the header 'X Bad', which is no header name",
                "Head.Length: 'length' is read from the header 'Content-Length', which the client sets itself for the request it builds",
                "Head.Typed: 'contentType' is read from the header 'Content-Type', which the client sets itself for the request it builds",
                "Head.Typed: 'framing' is read from the header 'Transfer-Encoding', which the client sets itself for the request it builds",
            ],
            client.Diagnostics.Where(d => d.Code == "SW2050" && d.Message.Contains("is read from the header", StringComparison.Ordinal))
                .Select(d => $"{d.Subject}: {d.Message[..d.Message.IndexOfAny([':', '.', '('])].TrimEnd()}").Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Entity_Tags_Are_Sent_As_They_Are()
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.Headers);

        // A quoted element and a weak tag keep their quotes on the way; the binder takes the
        // quotes off an element that is nothing but a quoted text.
        Assert.Equal(
            // (HttpClient knows this header and shows the line by its elements; it writes one line.)
            "GET /api/h/etags [If-None-Match: \"a\" | W/\"b,c\"] → Etags a|W/\"b,c\"",
            await Client.Value.CallAsync(backend, "HeadClient", "EtagsAsync", [new[] { "\"a\"", "W/\"b,c\"" }]));
    }

    [Fact]
    public async Task The_Parameters_Header_Wins_Over_A_Default_Header_Of_The_HttpClient()
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.Headers);
        using var http = new HttpClient(backend.CreateHandler()) { BaseAddress = new Uri("http://localhost/") };
        http.DefaultRequestHeaders.Add("X-Tenant", "fallback");
        http.DefaultRequestHeaders.Add("X-Other", "kept");

        var answer = (string[])(await Client.Value.ResultAsync(http, "HeadClient", "NamedAsync", "acme"))!;

        Assert.Equal(["Named acme"], answer);
    }

    [Fact]
    public async Task An_Element_With_A_Quote_Is_Refused_Before_The_Request()
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.Headers);

        var refused = await Assert.ThrowsAsync<ArgumentException>(
            () => Client.Value.CallAsync(backend, "HeadClient", "TextsAsync", [new[] { "a\"b", "c" }]));
        // Also a quoted text with more behind it, and a quote that is never closed.
        await Assert.ThrowsAsync<ArgumentException>(() => Client.Value.CallAsync(backend, "HeadClient", "TextsAsync", [new[] { "\"a\"b" }]));
        await Assert.ThrowsAsync<ArgumentException>(() => Client.Value.CallAsync(backend, "HeadClient", "TextsAsync", [new[] { "W/\"a" }]));

        Assert.Equal("tags", refused.ParamName);
    }

    [Fact]
    public void An_Object_And_A_Member_With_A_Header_Of_Its_Own_Are_Left_Out_And_Reported()
    {
        var client = Client.Value;

        Assert.Equal([], client.Parameters("HeadClient", "ObjectAsync"));
        Assert.Equal([], client.Parameters("HeadClient", "MembersAsync"));
        Assert.Equal(["listing"], client.Parameters("HeadClient", "ListAsync"));
        Assert.Equal(
            [
                "SW2007 Head.List: 'listing.Tenant' is bound from a header",
                "SW2050 Head.Members: 'marked' (Marked) is read from headers member by member",
                "SW2050 Head.Object: 'trace' (Trace) is read from headers member by member",
            ],
            client.Diagnostics.Where(d => d.Code is "SW2050" or "SW2007" && !d.Message.Contains("is read from the header", StringComparison.Ordinal))
                .Select(d => $"{d.Code} {d.Subject}: {d.Message[..d.Message.IndexOf(',', StringComparison.Ordinal)]}").Order(StringComparer.Ordinal));
    }
}
