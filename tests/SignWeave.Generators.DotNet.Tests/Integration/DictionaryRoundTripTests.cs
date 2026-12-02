using System.Reflection;
using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #290: a dictionary in a query or a form is sent as model binding reads it, as indexed pairs
/// (<c>map[0].Key=…&amp;map[0].Value=…</c>), which carry any key, and as <c>map=</c> when it is
/// empty. A dictionary model binding cannot read from the client's values (objects as values, an
/// <c>IReadOnlyDictionary</c>) is left out with a warning, as is any other type a query or a form
/// can't carry. What the framework does is pinned by <see cref="DictionaryBindingTests"/>.
/// </summary>
public sealed class DictionaryRoundTripTests
{
    internal const string Backend = """
        using System.Collections;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.AspNetCore.Mvc.ModelBinding;

        namespace Backend;

        public enum Color { Red, Green }
        public class Item { public int X { get; set; } }
        public class Filter { public Dictionary<string, string>? Tags { get; set; } public int Z { get; set; } }
        public class Strict { public Dictionary<string, int?> Counts { get; set; } = null!; }
        public class Shape { public Dictionary<string, Item>? Items { get; set; } public IReadOnlyDictionary<string, string>? Fixed { get; set; } public int Z { get; set; } }
        public class Upload { public Dictionary<string, int>? Counts { get; set; } public string? Name { get; set; } }

        public static class Show
        {
            public static string Of(object? value) => value is null ? "null"
                : value is IDictionary map ? "{" + string.Join(",", map.Keys.Cast<object>().Select(k => $"{k}={Of(map[k])}").Order(StringComparer.Ordinal)) + "}"
                : value is string text ? text
                : value is IEnumerable values ? "[" + string.Join(" ", values.Cast<object>().Select(Of)) + "]"
                : value is IFormattable number ? number.ToString(null, System.Globalization.CultureInfo.InvariantCulture)
                : value.ToString()!;
        }

        [ApiController, Route("api/maps")]
        public class MapsController : ControllerBase
        {
            [HttpGet("text")] public string[] Text([FromQuery] Dictionary<string, string>? map, [FromQuery] int z) => [$"{Show.Of(map)} {z}"];
            [HttpGet("numbers")] public string[] Numbers([FromQuery] Dictionary<int, double>? map) => [Show.Of(map)];
            [HttpGet("colors")] public string[] Colors([FromQuery] Dictionary<Color, List<int>>? map) => [Show.Of(map)];
            [HttpGet("named")] public string[] Named([FromQuery(Name = "m")] IDictionary<string, int?>? map) => [Show.Of(map)];
            [HttpGet("required")] public string[] Required([FromQuery, BindRequired] Dictionary<string, string> map) => [Show.Of(map)];
            [HttpGet("filter")] public string[] Find([FromQuery] Filter filter) => [$"{Show.Of(filter.Tags)} {filter.Z}"];
            [HttpGet("strict")] public string[] Counted([FromQuery] Strict s) => [Show.Of(s.Counts)];
            [HttpGet("unsendable")] public string[] Unsendable(
                [FromQuery] Dictionary<string, Item>? items, [FromQuery] IReadOnlyDictionary<string, string>? fixedMap, [FromQuery] List<Item>? list,
                [FromQuery] object? anything, [FromQuery] Shape shape) => [$"{shape.Z}"];
            [HttpPost("form")] public string[] Form([FromForm] Dictionary<string, string>? map, [FromForm] int z, [FromForm] List<Item>? things) => [$"{Show.Of(map)} {z}"];
            [HttpPost("upload")] public string[] Send([FromForm] Upload u) => [$"{Show.Of(u.Counts)} {u.Name}"];
        }
        """;

    private static readonly Lazy<InlineDotNetClient> Client = new(() => InlineDotNetClient.Generate(Backend));

    private static IReadOnlyDictionary<TKey, TValue> Map<TKey, TValue>(params (TKey Key, TValue Value)[] entries) where TKey : notnull
        => entries.ToDictionary(e => e.Key, e => e.Value);

    /// <summary>The call and the request its <c>…Url</c> method gives: the same URL, and the answer to each.</summary>
    private static async Task<string> Both(InlineBackend backend, string method, params object?[] arguments)
    {
        var called = await Client.Value.CallAsync(backend, "MapsClient", method, arguments);
        var type = Client.Value.Type("MapsClient");
        using var http = new HttpClient(backend.CreateHandler()) { BaseAddress = new Uri("http://localhost/") };
        var url = (Uri)type.GetMethod(method[..^"Async".Length] + "Url")!.Invoke(Activator.CreateInstance(type, http, null), arguments)!;
        var fetched = await backend.GetAsync(url.PathAndQuery);
        var sent = called.Split(" → ")[0];
        Assert.Equal(sent, $"GET {url.PathAndQuery}");
        Assert.Equal(called.Split(" → ")[1], System.Text.Json.JsonSerializer.Deserialize<string[]>(fetched[4..])![0]);
        return called;
    }

    [Fact]
    public async Task A_Dictionary_Parameter_Is_Sent_As_Indexed_Pairs()
    {
        await using var backend = await InlineBackend.HostAsync(Backend);
        var color = (string name) => Client.Value.Value("Color", name);
        var byColor = Activator.CreateInstance(typeof(Dictionary<,>).MakeGenericType(Client.Value.Type("Color"), typeof(IList<int>)))!;
        ((System.Collections.IDictionary)byColor).Add(color("Green"), new List<int> { 1, 2 });
        ((System.Collections.IDictionary)byColor).Add(color("Red"), new List<int> { 3 });

        var lines = new[]
        {
            await Both(backend, "TextAsync", Map(("a]b", "1"), ("x.y", "2"), ("a b&c=d", "3"), ("ä", (string?)null)), 7),
            await Both(backend, "TextAsync", Map<string, string>(), 7),
            await Both(backend, "TextAsync", null, 7),
            await Both(backend, "NumbersAsync", Map((1, 1.5), (-2, 2d))),
            await Both(backend, "ColorsAsync", byColor),
            await Both(backend, "NamedAsync", Map(("a", (int?)1), ("b", null))),
            await Both(backend, "NamedAsync", [null]),
            await Both(backend, "RequiredAsync", Map(("a", "1"))),
            await Both(backend, "FindAsync", Client.Value.Create("Filter", Map(("a", "1")), 7)),
            await Both(backend, "FindAsync", Client.Value.Create("Filter", Map<string, string>(), 7)),
            await Both(backend, "FindAsync", Client.Value.Create("Filter", null, 7)),
            await Both(backend, "CountedAsync", Client.Value.Create("Strict", Map<string, int?>())),
        };

        // Each key reaches the action as it is, also one with ] or . in it, and a null value as
        // null. An empty dictionary is map=, which the action reads as an empty one; a parameter
        // that is null is sent empty as well, where the action would otherwise read z=7 into it.
        // A member that is null is not sent, and the action reads null.
        var actual = string.Join("\n", lines);
        Assert.True(actual == """
            GET /api/maps/text?map%5B0%5D.Key=a%5Db&map%5B0%5D.Value=1&map%5B1%5D.Key=x.y&map%5B1%5D.Value=2&map%5B2%5D.Key=a%20b%26c%3Dd&map%5B2%5D.Value=3&map%5B3%5D.Key=%C3%A4&map%5B3%5D.Value=&z=7 → {a b&c=d=3,a]b=1,x.y=2,ä=null} 7
            GET /api/maps/text?map=&z=7 → {} 7
            GET /api/maps/text?map=&z=7 → {} 7
            GET /api/maps/numbers?map%5B0%5D.Key=1&map%5B0%5D.Value=1.5&map%5B1%5D.Key=-2&map%5B1%5D.Value=2 → {-2=2,1=1.5}
            GET /api/maps/colors?map%5B0%5D.Key=Green&map%5B0%5D.Value=1&map%5B0%5D.Value=2&map%5B1%5D.Key=Red&map%5B1%5D.Value=3 → {Green=[1 2],Red=[3]}
            GET /api/maps/named?m%5B0%5D.Key=a&m%5B0%5D.Value=1&m%5B1%5D.Key=b&m%5B1%5D.Value= → {a=1,b=null}
            GET /api/maps/named?m= → {}
            GET /api/maps/required?map%5B0%5D.Key=a&map%5B0%5D.Value=1 → {a=1}
            GET /api/maps/filter?Tags%5B0%5D.Key=a&Tags%5B0%5D.Value=1&Z=7 → {a=1} 7
            GET /api/maps/filter?Tags=&Z=7 → {} 7
            GET /api/maps/filter?Z=7 → null 7
            GET /api/maps/strict?Counts= → {}
            """, actual);
    }

    [Fact]
    public async Task What_The_Server_Refuses_Without_An_Entry_Is_Refused_Before_The_Request()
    {
        await using var backend = await InlineBackend.HostAsync(Backend);
        var type = Client.Value.Type("MapsClient");
        using var http = new HttpClient(backend.CreateHandler()) { BaseAddress = new Uri("http://localhost/") };
        var client = Activator.CreateInstance(type, http, null);

        // [BindRequired]: the action refuses map= as it refuses no key (DictionaryBindingTests).
        var empty = Assert.Throws<TargetInvocationException>(() => type.GetMethod("RequiredUrl")!.Invoke(client, [Map<string, string>()]));
        Assert.IsType<ArgumentException>(empty.InnerException);
        Assert.Contains("'map' must not be empty", empty.InnerException!.Message, StringComparison.Ordinal);

        // A collection as a value has no representation when it is empty: the action refuses the entry.
        var byColor = Activator.CreateInstance(typeof(Dictionary<,>).MakeGenericType(Client.Value.Type("Color"), typeof(IList<int>)))!;
        ((System.Collections.IDictionary)byColor).Add(Client.Value.Value("Color", "Red"), new List<int>());
        var emptyValue = Assert.Throws<TargetInvocationException>(() => type.GetMethod("ColorsUrl")!.Invoke(client, [byColor]));
        Assert.Contains("'map[Red]' must not be empty", emptyValue.InnerException!.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_Dictionary_In_A_Form_Is_Sent_As_Indexed_Fields()
    {
        await using var backend = await InlineBackend.HostAsync(Backend);

        var form = Client.Value.Create("MapsFormForm", 7, Map(("a]b", "1")));
        var empty = Client.Value.Create("MapsFormForm", 7, null);
        var upload = Client.Value.Create("MapsSendForm", Map(("a", 1), ("b", 2)), "n");

        Assert.Equal(
            [
                "POST /api/maps/form {map[0].Key=a]b&map[0].Value=1&z=7} → {a]b=1} 7",
                "POST /api/maps/form {map=&z=7} → {} 7",
                "POST /api/maps/upload {counts[0].Key=a&counts[0].Value=1&counts[1].Key=b&counts[1].Value=2&name=n} → {a=1,b=2} n",
            ],
            [
                await Client.Value.CallAsync(backend, "MapsClient", "FormAsync", form),
                await Client.Value.CallAsync(backend, "MapsClient", "FormAsync", empty),
                await Client.Value.CallAsync(backend, "MapsClient", "SendAsync", upload),
            ]);
    }

    [Fact]
    public void What_A_Query_Or_A_Form_Cannot_Carry_Is_Left_Out_With_A_Warning()
    {
        var client = Client.Value;

        // Objects as values bind by keys the client does not write (map[0].Value.X), an
        // IReadOnlyDictionary is never created, a list of objects is read by indexed members,
        // and object has no text: none is a parameter, member or field of the client.
        Assert.Equal(
            ["anything", "fixedMap", "items", "list", "shape.Fixed", "shape.Items"],
            client.Diagnostics.Where(d => d.Code == "SW2007").Select(d => d.Message.Split('\'')[1]).Order(StringComparer.Ordinal));
        Assert.Equal(["things"], client.Diagnostics.Where(d => d.Code == "SW2005").Select(d => d.Message.Split('\'')[1]));
        Assert.Equal(["shape"], client.Parameters("MapsClient", "UnsendableAsync"));
        Assert.Contains("public sealed record Shape(int Z);", client.Files.Single(f => f.RelativePath == "Contracts.cs").Contents, StringComparison.Ordinal);
        Assert.DoesNotContain("Things", client.RestClients, StringComparison.Ordinal);
        // A second look at the generated code: the empty form and the refusals are there.
        Assert.Contains("query.Add(\"map=\");", client.RestClients, StringComparison.Ordinal);
        Assert.Contains("has an empty key, which the server cannot read.", client.RestClients, StringComparison.Ordinal);
        Assert.Contains("must not be empty: the server refuses a request without an entry.", client.RestClients, StringComparison.Ordinal);
    }

    /// <summary>
    /// Types the model has no definition for (framework enums), dictionaries of other classes,
    /// a binder of its own and a controller without <c>[ApiController]</c> (#290). Measured by
    /// <c>DictionaryBindingTests.How_Other_Dictionaries_Framework_Enums_And_A_Binder_Of_Its_Own_Are_Bound</c>.
    /// </summary>
    internal const string Other = """
        using System.Collections;
        using System.Net;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.AspNetCore.Mvc.ModelBinding;

        namespace Backend;

        public class Tags : Dictionary<string, string> { }

        // Read from one text by the backend's own code: TryParse on a struct, a type converter on a record.
        public readonly record struct Money(decimal Amount)
        {
            public static bool TryParse(string? s, IFormatProvider? provider, out Money money)
            {
                var ok = decimal.TryParse(s?.TrimStart('$'), System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var amount);
                money = new Money(amount);
                return ok;
            }
            public override string ToString() => "$" + Amount.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        [System.ComponentModel.TypeConverter(typeof(CodeConverter))]
        public sealed record Code(string Text) { public override string ToString() => "#" + Text; }
        public sealed class CodeConverter : System.ComponentModel.TypeConverter
        {
            public override bool CanConvertFrom(System.ComponentModel.ITypeDescriptorContext? context, Type sourceType) => sourceType == typeof(string);
            public override object? ConvertFrom(System.ComponentModel.ITypeDescriptorContext? context, System.Globalization.CultureInfo? culture, object value) => new Code((string)value);
        }

        // A binder of its own on the type that reads the members, as the default binder would.
        public class MemberBinder : IModelBinder
        {
            public Task BindModelAsync(ModelBindingContext context)
            {
                var prefix = string.IsNullOrEmpty(context.ModelName) ? "" : context.ModelName + ".";
                var x = context.ValueProvider.GetValue(prefix + "X").FirstValue;
                var y = context.ValueProvider.GetValue(prefix + "Y").FirstValue;
                if (x is null && y is null)
                    return Task.CompletedTask;
                context.Result = ModelBindingResult.Success(new Range2 { X = int.Parse(x ?? "0"), Y = int.Parse(y ?? "0") });
                return Task.CompletedTask;
            }
        }
        [ModelBinder(typeof(MemberBinder))]
        public class Range2 { public int X { get; set; } public int Y { get; set; } }
        public class Label { public string? Text { get; set; } }
        public class UpperBinder : IModelBinder
        {
            public Task BindModelAsync(ModelBindingContext context)
            {
                var text = (context.ValueProvider.GetValue(context.ModelName).FirstValue ?? "nothing").ToUpperInvariant();
                context.Result = ModelBindingResult.Success(new Label { Text = text });
                return Task.CompletedTask;
            }
        }

        public static class Show
        {
            public static string Of(object? value) => value is null ? "null"
                : value is IDictionary map ? "{" + string.Join(",", map.Keys.Cast<object>().Select(k => $"{k}={Of(map[k])}").Order(StringComparer.Ordinal)) + "}"
                : value is string text ? text
                : value is IEnumerable values ? "[" + string.Join(" ", values.Cast<object>().Select(Of)) + "]"
                : value.ToString()!;
        }

        [ApiController, Route("api/other")]
        public class OtherController : ControllerBase
        {
            [HttpGet("dow")] public string[] Dow([FromQuery] DayOfWeek d, [FromQuery] HttpStatusCode? s) => [$"{d} {Show.Of(s)}"];
            [HttpGet("days")] public string[] Days([FromQuery] List<DayOfWeek>? days) => [Show.Of(days)];
            [HttpGet("mapdow")] public string[] MapDow([FromQuery] Dictionary<string, DayOfWeek>? map) => [Show.Of(map)];
            [HttpGet("tags")] public string[] TagsOf([FromQuery] Tags? map) => [Show.Of(map)];
            [HttpGet("sorted")] public string[] Sorted([FromQuery] SortedDictionary<string, string>? map) => [Show.Of(map)];
            [HttpGet("binder")] public string[] Binder([ModelBinder(typeof(UpperBinder))] Label label) => [label.Text ?? "null"];
            [HttpGet("qbinder")] public string[] QBinder([FromQuery, ModelBinder(typeof(UpperBinder))] Label label) => [label.Text ?? "null"];
            [HttpPost("must")] public string[] Must([FromForm, BindRequired] Dictionary<string, string> map) => [Show.Of(map)];
            [HttpGet("range")] public string[] RangeQ([FromQuery] Range2? r) => [r is null ? "null" : $"{r.X},{r.Y}"];
            [HttpGet("rangeu")] public string[] RangeU(Range2? r) => [r is null ? "null" : $"{r.X},{r.Y}"];
            [HttpGet("monies")] public string[] Monies([FromQuery] List<Money>? v) => [Show.Of(v)];
            [HttpGet("codes")] public string[] Codes([FromQuery] Dictionary<Code, List<Money>>? map) => [Show.Of(map)];
            [HttpPost("monies")] public string[] MoneyForm([FromForm] Money[]? v) => [Show.Of(v)];
        }

        [Route("api/plain")]
        public class PlainController : Controller
        {
            [HttpGet("map")] public string[] Map(Dictionary<string, string>? map, int z) => [Show.Of(map) + " " + z];
        }
        """;

    private static readonly Lazy<InlineDotNetClient> OtherClient = new(() => InlineDotNetClient.Generate(Other));

    [Fact]
    public async Task Framework_Enums_Other_Dictionaries_And_A_Binder_Of_Its_Own_Are_Sent()
    {
        var client = OtherClient.Value;
        await using var backend = await InlineBackend.HostAsync(Other);

        // A framework enum the model has no definition for is sent as its text, as before #290;
        // so are its collections and a dictionary of it. A class derived from a dictionary and a
        // SortedDictionary are dictionaries in the client. Without [ApiController] a dictionary
        // without a source is sent from the query. A type the backend parses itself is a string,
        // also in a collection and in a dictionary.
        var actual = string.Join("\n", new[]
        {
            await client.CallAsync(backend, "OtherClient", "DowAsync", DayOfWeek.Tuesday, System.Net.HttpStatusCode.NotFound),
            await client.CallAsync(backend, "OtherClient", "DaysAsync", new List<object> { DayOfWeek.Monday, DayOfWeek.Friday }),
            await client.CallAsync(backend, "OtherClient", "MapDowAsync", Map<string, object?>(("a", DayOfWeek.Sunday))),
            await client.CallAsync(backend, "OtherClient", "TagsOfAsync", Map(("a]b", "1"))),
            await client.CallAsync(backend, "OtherClient", "SortedAsync", Map(("b", "1"), ("a", "2"))),
            await client.CallAsync(backend, "PlainClient", "MapAsync", Map<string, string>(), 7),
            await client.CallAsync(backend, "OtherClient", "MoniesAsync", new List<string> { "$1.5", "$2" }),
            await client.CallAsync(backend, "OtherClient", "CodesAsync", Map<string, IList<string>>(("a", new List<string> { "$1", "$2" }))),
            await client.CallAsync(backend, "OtherClient", "MoneyFormAsync", client.Create("OtherMoneyFormForm", new object?[] { new[] { "$3" } })),
        });
        Assert.True(actual == """
            GET /api/other/dow?d=Tuesday&s=NotFound → Tuesday NotFound
            GET /api/other/days?days=Monday&days=Friday → [Monday Friday]
            GET /api/other/mapdow?map%5B0%5D.Key=a&map%5B0%5D.Value=Sunday → {a=Sunday}
            GET /api/other/tags?map%5B0%5D.Key=a%5Db&map%5B0%5D.Value=1 → {a]b=1}
            GET /api/other/sorted?map%5B0%5D.Key=b&map%5B0%5D.Value=1&map%5B1%5D.Key=a&map%5B1%5D.Value=2 → {a=2,b=1}
            GET /api/plain/map?map=&z=7 → {} 7
            GET /api/other/monies?v=%241.5&v=%242 → [$1.5 $2]
            GET /api/other/codes?map%5B0%5D.Key=a&map%5B0%5D.Value=%241&map%5B0%5D.Value=%242 → {#a=[$1 $2]}
            POST /api/other/monies {v=$3} → [$3]
            """, actual);
        Assert.DoesNotContain(client.Diagnostics, d => d.Code is "SW2007" or "SW2030" or "SW2005");
        // The text-read types are strings in the client, in a collection and in a dictionary too.
        Assert.Contains("MoniesAsync(global::System.Collections.Generic.IList<string>? v", client.RestClients, StringComparison.Ordinal);
        Assert.Contains("CodesAsync(global::System.Collections.Generic.IReadOnlyDictionary<string, global::System.Collections.Generic.IList<string>>? map", client.RestClients, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_Binder_Of_Its_Own_Gets_What_It_Got_Before_And_A_Warning()
    {
        var client = OtherClient.Value;
        await using var backend = await InlineBackend.HostAsync(Other);

        // Under [FromQuery] the client sends what the default binder reads, as before #290: a
        // binder that reads the members (MemberBinder) gets them, one that reads one text under
        // the parameter's name (UpperBinder) does not. Without a source attribute the object
        // was sent as its ToString(), which no binder reads; now it is a string, which the text
        // binder reads. Either way SW2023 says that the client cannot know.
        var actual = string.Join("\n", new[]
        {
            await client.CallAsync(backend, "OtherClient", "RangeQAsync", client.Create("Range2", 1, 2)),
            await client.CallAsync(backend, "OtherClient", "QBinderAsync", client.Create("Label", "abc")),
            await client.CallAsync(backend, "OtherClient", "BinderAsync", "abc"),
            await Describe(() => client.CallAsync(backend, "OtherClient", "RangeUAsync", "1,2")),
        });
        Assert.True(actual == """
            GET /api/other/range?X=1&Y=2 → 1,2
            GET /api/other/qbinder?Text=abc → NOTHING
            GET /api/other/binder?label=abc → ABC
            GET /api/other/rangeu?r=1%2C2 → null
            """, actual);
        Assert.Equal(
            ["'label' is read by the model binder UpperBinder", "'label' is read by the model binder UpperBinder", "'r' is read by the model binder MemberBinder", "'r' is read by the model binder MemberBinder"],
            client.Diagnostics.Where(d => d.Code == "SW2023").Select(d => d.Message[..d.Message.IndexOf(',', StringComparison.Ordinal)]).Order(StringComparer.Ordinal));
    }

    private static async Task<string> Describe(Func<Task<string>> call)
    {
        try
        {
            return await call();
        }
        catch (HttpRequestException e)
        {
            return $"{e.StatusCode}";
        }
    }

    [Fact]
    public async Task An_Empty_Form_Dictionary_With_BindRequired_And_An_Empty_Key_Are_Refused()
    {
        var client = OtherClient.Value;
        await using var backend = await InlineBackend.HostAsync(Other);

        // [BindRequired] on a form dictionary refuses even map=, the empty one.
        var empty = await Assert.ThrowsAsync<ArgumentException>(() => client.CallAsync(backend, "OtherClient", "MustAsync", client.Create("OtherMustForm", Map<string, string>())));
        Assert.Contains("'map' must not be empty", empty.Message, StringComparison.Ordinal);
        Assert.Equal("POST /api/other/must {map[0].Key=a&map[0].Value=1} → {a=1}", await client.CallAsync(backend, "OtherClient", "MustAsync", client.Create("OtherMustForm", Map(("a", "1")))));

        // The empty key makes the server fail: the client refuses it, in the query and in a form.
        var key = await Assert.ThrowsAsync<ArgumentException>(() => client.CallAsync(backend, "OtherClient", "TagsOfAsync", Map(("", "1"))));
        Assert.Contains("'map' has an empty key", key.Message, StringComparison.Ordinal);
        await Assert.ThrowsAsync<ArgumentException>(() => client.CallAsync(backend, "OtherClient", "MustAsync", client.Create("OtherMustForm", Map(("", "1")))));
    }
}
