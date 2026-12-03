using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #302: how model binding reads a type the client has no definition for (a framework enum,
/// <c>char</c>, <c>IPAddress</c>, <c>Version</c>, <c>Uri</c>, <c>CultureInfo</c>,
/// <c>TimeZoneInfo</c>), asked of a hosted backend under <c>[ApiController]</c>, in every position
/// a query or a form has: a parameter, a collection parameter, a member of a query object, a field
/// of a form, an element of a form collection, and the value and key of a dictionary.
/// </summary>
public sealed class FrameworkValueBindingTests
{
    private const string Backend = """
        using System.Collections;
        using System.Globalization;
        using System.Net;
        using Microsoft.AspNetCore.Mvc;

        namespace Backend;

        public static class Show
        {
            public static string Of(object? value) => value switch
            {
                null => "null",
                string text => text,
                IDictionary map => "{" + string.Join(",", map.Keys.Cast<object>().Select(k => $"{Of(k)}={Of(map[k])}")) + "}",
                IEnumerable values => "[" + string.Join(" ", values.Cast<object>().Select(Of)) + "]",
                _ => value.ToString()!,
            };
        }

        public class Holder<T> { public T? V { get; set; } public List<T>? L { get; set; } public Dictionary<string, T>? D { get; set; } }
        public class DayHolder : Holder<DayOfWeek?> { }
        public class CharHolder : Holder<char?> { }
        public class AddressHolder : Holder<IPAddress> { }
        public class VersionHolder : Holder<Version> { }
        public class UriHolder : Holder<Uri> { }
        public class CultureHolder : Holder<CultureInfo> { }
        public class ZoneHolder : Holder<TimeZoneInfo> { }

        [ApiController, Route("v")]
        public class ValuesController : ControllerBase
        {
            [HttpGet("day")] public string Day([FromQuery] DayOfWeek? v, [FromQuery] List<DayOfWeek>? l, [FromQuery] Dictionary<DayOfWeek, int>? k) => $"{Show.Of(v)} {Show.Of(l)} {Show.Of(k)}";
            [HttpGet("day/o")] public string DayO([FromQuery] DayHolder o) => $"{Show.Of(o.V)} {Show.Of(o.L)} {Show.Of(o.D)}";
            [HttpPost("day")] public string DayF([FromForm] DayHolder o) => $"{Show.Of(o.V)} {Show.Of(o.L)} {Show.Of(o.D)}";
            [HttpPost("day/l")] public string DayL([FromForm] DayOfWeek[]? v) => Show.Of(v);
            [HttpGet("char/o")] public string CharO([FromQuery] CharHolder o) => $"{Show.Of(o.V)} {Show.Of(o.L)} {Show.Of(o.D)}";
            [HttpPost("char")] public string CharF([FromForm] CharHolder o) => $"{Show.Of(o.V)} {Show.Of(o.L)} {Show.Of(o.D)}";
            [HttpGet("ip/o")] public string AddressO([FromQuery] AddressHolder o) => $"{Show.Of(o.V)} {Show.Of(o.L)} {Show.Of(o.D)}";
            [HttpPost("ip")] public string AddressF([FromForm] AddressHolder o) => $"{Show.Of(o.V)} {Show.Of(o.L)} {Show.Of(o.D)}";
            [HttpPost("ip/p")] public string AddressP([FromForm] IPAddress? v) => Show.Of(v);
            [HttpGet("version/o")] public string VersionO([FromQuery] VersionHolder o) => $"{Show.Of(o.V)} {Show.Of(o.L)} {Show.Of(o.D)}";
            [HttpPost("version")] public string VersionF([FromForm] VersionHolder o) => $"{Show.Of(o.V)} {Show.Of(o.L)} {Show.Of(o.D)}";
            [HttpGet("uri/o")] public string UriO([FromQuery] UriHolder o) => $"{Show.Of(o.V)} {Show.Of(o.L)} {Show.Of(o.D)}";
            [HttpPost("uri")] public string UriF([FromForm] UriHolder o) => $"{Show.Of(o.V)} {Show.Of(o.L)} {Show.Of(o.D)}";
            [HttpGet("culture/o")] public string CultureO([FromQuery] CultureHolder o) => $"{Show.Of(o.V)} {Show.Of(o.L)} {Show.Of(o.D)}";
            [HttpPost("culture")] public string CultureF([FromForm] CultureHolder o) => $"{Show.Of(o.V)} {Show.Of(o.L)} {Show.Of(o.D)}";
            [HttpPost("culture/p")] public string CultureP([FromForm] CultureInfo? v) => Show.Of(v);
            [HttpGet("zone/o")] public string ZoneO([FromQuery] ZoneHolder o) => $"{Show.Of(o.V)} {Show.Of(o.L)} {Show.Of(o.D)}";
        }
        """;

    private static async Task<string> Answer(InlineBackend backend, string method, string path, params (string Key, string Value)[] pairs)
    {
        using var request = method == "GET"
            ? new HttpRequestMessage(HttpMethod.Get, path + "?" + string.Join("&", pairs.Select(p => Uri.EscapeDataString(p.Key) + "=" + Uri.EscapeDataString(p.Value))))
            : new HttpRequestMessage(HttpMethod.Post, path) { Content = Form(pairs) };
        try
        {
            using var response = await backend.Http.SendAsync(request);
            return response.IsSuccessStatusCode ? await response.Content.ReadAsStringAsync() : $"{(int)response.StatusCode}";
        }
        catch (Exception e) when (e is InvalidOperationException or MissingMethodException)
        {
            // The test server hands the application's exception to the caller: a 500.
            return "500";
        }
    }

    private static MultipartFormDataContent Form(IEnumerable<(string Key, string Value)> pairs)
    {
        var form = new MultipartFormDataContent();
        foreach (var (key, value) in pairs)
            form.Add(new StringContent(value), key);
        return form;
    }

    private static (string, string)[] Holder(string value) => [("V", value), ("L", value), ("L", value), ("D[0].Key", "k"), ("D[0].Value", value)];

    [Fact]
    public async Task A_Type_Read_From_One_Text_Binds_In_Every_Position_From_That_Text()
    {
        await using var backend = await InlineBackend.HostAsync(Backend);

        string[] lines =
        [
            // A framework enum: by name, in any case, and by number, as a parameter, an element,
            // a key, a member and a form field.
            await Answer(backend, "GET", "/v/day", ("v", "Monday"), ("l", "friday"), ("l", "2"), ("k[0].Key", "Sunday"), ("k[0].Value", "1")),
            await Answer(backend, "GET", "/v/day/o", Holder("Tuesday")),
            await Answer(backend, "POST", "/v/day", Holder("3")),
            await Answer(backend, "POST", "/v/day/l", ("v", "Monday"), ("v", "6")),
            await Answer(backend, "GET", "/v/day", ("v", "8")),
            // Types with a type converter or TryParse of the framework.
            await Answer(backend, "GET", "/v/char/o", Holder("x")),
            await Answer(backend, "POST", "/v/char", Holder("y")),
            await Answer(backend, "GET", "/v/char/o", ("V", "xy")),
            await Answer(backend, "GET", "/v/ip/o", Holder("10.0.0.1")),
            await Answer(backend, "POST", "/v/ip", Holder("::1")),
            await Answer(backend, "POST", "/v/ip/p", ("v", "10.0.0.2")),
            await Answer(backend, "GET", "/v/version/o", Holder("1.2.3")),
            await Answer(backend, "POST", "/v/version", Holder("4.5")),
            await Answer(backend, "GET", "/v/uri/o", Holder("https://example.org/a?b=c")),
            await Answer(backend, "POST", "/v/uri", Holder("x/y")),
            await Answer(backend, "GET", "/v/culture/o", Holder("de-DE")),
            await Answer(backend, "POST", "/v/culture", Holder("fr-FR")),
            await Answer(backend, "POST", "/v/culture/p", ("v", "it-IT")),
            // No converter and no TryParse: nothing binds it from a text.
            await Answer(backend, "GET", "/v/zone/o", Holder("UTC")),
        ];

        // A [FromForm] IPAddress or CultureInfo is one form value, not a form of its members.
        Assert.Equal(
            [
                "Monday [Friday Tuesday] {Sunday=1}",
                "Tuesday [Tuesday Tuesday] {k=Tuesday}",
                "Wednesday [Wednesday Wednesday] {k=Wednesday}",
                "[Monday Saturday]",
                "400",
                "x [x x] {k=x}",
                "y [y y] {k=y}",
                "400",
                "10.0.0.1 [10.0.0.1 10.0.0.1] {k=10.0.0.1}",
                "::1 [::1 ::1] {k=::1}",
                "10.0.0.2",
                "1.2.3 [1.2.3 1.2.3] {k=1.2.3}",
                "4.5 [4.5 4.5] {k=4.5}",
                "https://example.org/a?b=c [https://example.org/a?b=c https://example.org/a?b=c] {k=https://example.org/a?b=c}",
                "x/y [x/y x/y] {k=x/y}",
                "de-DE [de-DE de-DE] {k=de-DE}",
                "fr-FR [fr-FR fr-FR] {k=fr-FR}",
                "it-IT",
                "400",
            ],
            lines);
    }
}
