using System.Net;
using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #302: a type the client has no definition for (a framework enum, <c>char</c>,
/// <c>IPAddress</c>, <c>Version</c>, <c>CultureInfo</c>) as a member of a query object or a form,
/// and in a form collection, follows the rule of a single query parameter: <c>object</c> where
/// the client's type holds it so (<c>SW4002</c>), <c>string</c> where the backend reads it from
/// its own text, sent as text either way. The client named such a type before, which it never
/// generates (CS0246). What the framework does is pinned by <see cref="FrameworkValueBindingTests"/>.
/// </summary>
public sealed class FrameworkValueRoundTripTests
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

        public class Filter
        {
            public DayOfWeek? Day { get; set; }
            public List<DayOfWeek>? Days { get; set; }
            public char? Letter { get; set; }
            public IPAddress? Address { get; set; }
            public Version? Release { get; set; }
            public CultureInfo? Culture { get; set; }
            public Dictionary<string, IPAddress>? Hosts { get; set; }
            public override string ToString() => string.Join(" ", new object?[] { Day, Days, Letter, Address, Release, Culture, Hosts }.Select(Show.Of));
        }

        [ApiController, Route("api/values")]
        public class ValuesController : ControllerBase
        {
            [HttpGet("find")] public string[] Find([FromQuery] Filter filter) => [filter.ToString()];
            [HttpPost("upload")] public string[] Upload([FromForm] Filter filter) => [filter.ToString()];
            [HttpPost("days")] public string[] Days([FromForm] List<DayOfWeek>? days, [FromForm] DayOfWeek[]? more) => [Show.Of(days) + " " + Show.Of(more)];
            [HttpPost("address")] public string[] Address([FromForm] IPAddress address, [FromForm] CultureInfo? culture) => [Show.Of(address) + " " + Show.Of(culture)];
        }
        """;

    private static readonly Lazy<InlineDotNetClient> Client = new(() => InlineDotNetClient.Generate(Backend));

    [Fact]
    public async Task Each_Value_Is_Sent_As_Its_Text_And_Arrives()
    {
        await using var backend = await InlineBackend.HostAsync(Backend);
        var client = Client.Value;

        // The caller passes what the client's type holds: an object, which the client writes as
        // its text (an enum by number in a form, which the server reads as well), or a string.
        var filter = client.Create("Filter", DayOfWeek.Tuesday, new List<object> { DayOfWeek.Monday, 5 }, 'x', IPAddress.Parse("10.0.0.1"),
            new Version(1, 2, 3), "de-DE", new Dictionary<string, object> { ["a"] = IPAddress.IPv6Loopback });
        var upload = client.Create("ValuesUploadForm", "Sunday", new List<object> { DayOfWeek.Friday }, "y", "::1", "4.5", "fr-FR",
            new Dictionary<string, string> { ["b"] = "10.0.0.2" });

        Assert.Equal(
            [
                "GET /api/values/find?Day=Tuesday&Days=Monday&Days=5&Letter=x&Address=10.0.0.1&Release=1.2.3&Culture=de-DE&Hosts%5B0%5D.Key=a&Hosts%5B0%5D.Value=%3A%3A1"
                    + " → Tuesday [Monday Friday] x 10.0.0.1 1.2.3 de-DE {a=::1}",
                "POST /api/values/upload {day=Sunday&days=5&letter=y&address=::1&release=4.5&culture=fr-FR&hosts[0].Key=b&hosts[0].Value=10.0.0.2}"
                    + " → Sunday [Friday] y ::1 4.5 fr-FR {b=10.0.0.2}",
                "POST /api/values/days {days=1&days=5&more=6} → [Monday Friday] [Saturday]",
                "POST /api/values/address {address=10.0.0.3&culture=it-IT} → 10.0.0.3 it-IT",
            ],
            [
                await client.CallAsync(backend, "ValuesClient", "FindAsync", filter),
                await client.CallAsync(backend, "ValuesClient", "UploadAsync", upload),
                await client.CallAsync(backend, "ValuesClient", "DaysAsync", client.Create("ValuesDaysForm", new List<object> { DayOfWeek.Monday, DayOfWeek.Friday }, new object[] { 6 })),
                await client.CallAsync(backend, "ValuesClient", "AddressAsync", client.Create("ValuesAddressForm", "10.0.0.3", "it-IT")),
            ]);
    }

    [Fact]
    public void No_Position_Names_A_Type_The_Client_Does_Not_Generate()
    {
        var client = Client.Value;

        Assert.DoesNotContain("DayOfWeek", client.RestClients, StringComparison.Ordinal);
        Assert.Contains("public sealed record ValuesDaysForm(global::System.Collections.Generic.IList<object>? Days = null, object[]? More = null);", client.RestClients, StringComparison.Ordinal);
        Assert.Contains("public sealed record ValuesAddressForm(string Address, string? Culture = null);", client.RestClients, StringComparison.Ordinal);
        // No warning says that a member is left out; SW4002 says which types are the any-type.
        Assert.DoesNotContain(client.Diagnostics, d => d.Code is "SW2005" or "SW2007");
        Assert.Contains(client.Diagnostics, d => d.Code == "SW4002" && d.Subject == "Values.Days");
    }
}
