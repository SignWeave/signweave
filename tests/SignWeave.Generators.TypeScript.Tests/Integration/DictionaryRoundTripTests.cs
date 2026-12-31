using SignWeave.Roslyn.Extraction;
using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #290: a dictionary in a query or a form is sent as model binding reads it, as indexed pairs
/// (<c>map[0].Key=…&amp;map[0].Value=…</c>), which carry any key, and as <c>map=</c> when it is
/// empty; a method's <c>url</c> gives the same query. A dictionary model binding cannot read
/// from the client's values is left out with a warning, as is any other type a query or a form
/// can't carry. What the framework does is pinned by <c>DictionaryBindingTests</c> in the .NET
/// generator's tests.
/// </summary>
public sealed class DictionaryRoundTripTests
{
    private const string Backend = """
        using System.Collections;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.AspNetCore.Mvc.ModelBinding;

        namespace Backend;

        public enum Color { Red, Green }
        public class Item { public int X { get; set; } }
        public class Filter { public Dictionary<string, string>? Tags { get; set; } public int Z { get; set; } }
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
            [HttpGet("text")] public string[] Text([FromQuery] Dictionary<string, string?>? map, [FromQuery] int z) => [$"{Show.Of(map)} {z}"];
            [HttpGet("colors")] public string[] Colors([FromQuery] Dictionary<Color, List<int>>? map) => [Show.Of(map)];
            [HttpGet("required")] public string[] Required([FromQuery, BindRequired] Dictionary<string, string> map) => [Show.Of(map)];
            [HttpGet("filter")] public string[] Find([FromQuery] Filter filter) => [$"{Show.Of(filter.Tags)} {filter.Z}"];
            [HttpGet("unsendable")] public string[] Unsendable(
                [FromQuery] Dictionary<string, Item>? items, [FromQuery] IReadOnlyDictionary<string, string>? fixedMap, [FromQuery] List<Item>? list,
                [FromQuery] object? anything, [FromQuery] Shape shape) => [$"{shape.Z}"];
            [HttpPost("form")] public string[] Form([FromForm] Dictionary<string, string>? map, [FromForm] int z, [FromForm] List<Item>? things) => [$"{Show.Of(map)} {z}"];
            [HttpPost("upload")] public string[] Send([FromForm] Upload u) => [$"{Show.Of(u.Counts)} {u.Name}"];
        }
        """;

    private static readonly Lazy<(IReadOnlyList<EmittedFile> Files, IReadOnlyList<string> Warnings)> Generated = new(() =>
    {
        var extraction = SymbolExtractor.ExtractFromCompilation(InlineBackend.Compile(Backend), new ExtractionOptions
        {
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Backend",
            Target = "typescript",
            Config = TestConfig.WithoutValidationArm(),
        });
        var files = TypeScriptGenerator.Generate(extraction.Model, new GeneratorOptions { GeneratorVersion = "0.1.0-test", EmitBanner = false });
        return (files, extraction.Diagnostics.Where(d => d.Code is "SW2005" or "SW2007").Select(d => $"{d.Code} {d.Message.Split('\'')[1]}").ToList());
    });

    private static string File(string path) => Generated.Value.Files.First(f => f.RelativePath == path).Contents;

    private const string Script = """
        import { createMapsClient } from "./rest-client";
        import { adapter } from "./recorder";
        import { ok } from "./runtime/http-adapter";

        async function attempt(call: () => Promise<unknown>): Promise<void> {
            try {
                console.log("RESULT " + JSON.stringify(await call()));
            } catch (error) {
                console.log("RESULT " + JSON.stringify(error instanceof RangeError ? "RangeError: " + error.message : String(error)));
            }
        }

        async function main(): Promise<void> {
            const maps = createMapsClient(adapter);
            const odd = { "a]b": "1", "x.y": "2", "a b&c=d": "3", "[0]": null };
            await attempt(async () => [maps.text.url({ map: odd, z: 7 }), await ok(maps.text({ map: odd, z: 7 }))]);
            await attempt(async () => [maps.text.url({ map: {}, z: 7 }), await ok(maps.text({ map: {}, z: 7 }))]);
            await attempt(async () => [maps.text.url({ map: null, z: 7 }), await ok(maps.text({ map: null, z: 7 }))]);
            await attempt(async () => [maps.colors.url({ map: { Green: [1, 2], Red: [3] } }), await ok(maps.colors({ map: { Green: [1, 2], Red: [3] } }))]);
            await attempt(async () => [maps.required.url({ map: { a: "1" } }), await ok(maps.required({ map: { a: "1" } }))]);
            await attempt(async () => [maps.find.url({ Tags: { a: "1" }, Z: 7 }), await ok(maps.find({ Tags: { a: "1" }, Z: 7 }))]);
            await attempt(async () => [maps.find.url({ Tags: {}, Z: 7 }), await ok(maps.find({ Tags: {}, Z: 7 }))]);
            await attempt(async () => [maps.find.url({ Tags: null, Z: 7 }), await ok(maps.find({ Tags: null, Z: 7 }))]);
            await attempt(() => ok(maps.form({ map: { "a]b": "1" }, z: 7 })));
            await attempt(() => ok(maps.form({ z: 7 })));
            await attempt(() => ok(maps.send({ counts: { a: 1, b: 2 }, name: "n" })));
            await attempt(async () => maps.required.url({ map: {} }));
            await attempt(async () => maps.colors.url({ map: { Red: [] } }));
        }

        void main();
        """;

    [TypeScriptFact]
    public async Task A_Dictionary_Is_Sent_As_Indexed_Pairs_And_Its_Url_Has_The_Same_Query()
    {
        await using var backend = await InlineBackend.HostAsync(Backend);

        // The requests the calls send, without the lines the script prints itself.
        var requests = TypeScriptCheck.Run([.. Generated.Value.Files.Select(f => (f.RelativePath, f.Contents)), ("recorder.ts", RecordedRequests.Recorder), ("main.ts", Script)], "main.ts")
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(line => !line.StartsWith("RESULT ", StringComparison.Ordinal))
            .Select(RecordedRequest.Parse)
            .ToList();
        var results = await ReplayedResponses.RoundTripAsync(Generated.Value.Files, Script, backend.Http);

        // Each key reaches the action as it is, also one with ] or . in it, and a null value as
        // null. An empty dictionary is map=, which the action reads as an empty one; a parameter
        // that is null is sent empty as well, where the action would otherwise read z=7 into it.
        // A member that is null is not sent, and the action reads null.
        string[] expected =
            [
                """["/api/maps/text?map%5B0%5D.Key=a%5Db&map%5B0%5D.Value=1&map%5B1%5D.Key=x.y&map%5B1%5D.Value=2&map%5B2%5D.Key=a+b%26c%3Dd&map%5B2%5D.Value=3&map%5B3%5D.Key=%5B0%5D&map%5B3%5D.Value=&z=7",["{[0]=null,a b&c=d=3,a]b=1,x.y=2} 7"]]""",
                """["/api/maps/text?map=&z=7",["{} 7"]]""",
                """["/api/maps/text?map=&z=7",["{} 7"]]""",
                """["/api/maps/colors?map%5B0%5D.Key=Green&map%5B0%5D.Value=1&map%5B0%5D.Value=2&map%5B1%5D.Key=Red&map%5B1%5D.Value=3",["{Green=[1 2],Red=[3]}"]]""",
                """["/api/maps/required?map%5B0%5D.Key=a&map%5B0%5D.Value=1",["{a=1}"]]""",
                """["/api/maps/filter?Tags%5B0%5D.Key=a&Tags%5B0%5D.Value=1&Z=7",["{a=1} 7"]]""",
                """["/api/maps/filter?Tags=&Z=7",["{} 7"]]""",
                """["/api/maps/filter?Z=7",["null 7"]]""",
                """["{a]b=1} 7"]""",
                """["{} 7"]""",
                """["{a=1,b=2} n"]""",
                // [BindRequired]: the action refuses map= as it refuses no key; an empty collection
                // as a value has no representation, and the action refuses the entry.
                "\"RangeError: The dictionary 'map' must not be empty: the server refuses a request without an entry.\"",
                "\"RangeError: The collection 'map[Red]' must not be empty: a query or a form has no representation for an empty one, and the server refuses a request without it.\"",
            ];
        var actual = string.Join("\n", results.Select(r => r.GetRawText()));
        Assert.True(actual == string.Join("\n", expected), actual);

        // The call requests what its url gives, and a form carries the same pairs as fields.
        Assert.Equal(
            [
                .. results.Take(8).Select(r => r[0].GetString()!),
                "map[0].Key=a]b&map[0].Value=1&z=7",
                "map=&z=7",
                "counts[0].Key=a&counts[0].Value=1&counts[1].Key=b&counts[1].Value=2&name=n",
            ],
            requests.Select(r => r.Form.Count > 0 ? string.Join("&", r.Form.Select(f => $"{f.Key}={f.Value}")) : r.Url));
    }

    [Fact]
    public void What_A_Query_Or_A_Form_Cannot_Carry_Is_Left_Out_With_A_Warning()
    {
        var rest = File("rest-client.ts");

        // Objects as values bind by keys the client does not write (map[0].Value.X), an
        // IReadOnlyDictionary is never created, a list of objects is read by indexed members,
        // and object has no text: none is a parameter, member or field of the client.
        Assert.Contains("async unsendable(shape: Shape, options?: RequestOptions)", rest, StringComparison.Ordinal);
        Assert.Contains("async form(form: { map?: { [key: string]: string } | undefined; z: number }, options?: RequestOptions)", rest, StringComparison.Ordinal);
        Assert.Contains("export interface Shape {\n    Z?: number | undefined;\n}", File("schema.ts"), StringComparison.Ordinal);
        Assert.DoesNotContain("[object", rest, StringComparison.Ordinal);
        Assert.Equal(
            ["SW2005 things", "SW2007 anything", "SW2007 fixedMap", "SW2007 items", "SW2007 list", "SW2007 shape.Fixed", "SW2007 shape.Items"],
            Generated.Value.Warnings.Order(StringComparer.Ordinal));
    }

    /// <summary>
    /// Framework enums the model has no definition for, other dictionary classes, a binder of its
    /// own, a controller without <c>[ApiController]</c>, and an enum whose wire names differ from
    /// its member names (#290). What the framework does is pinned by <c>DictionaryBindingTests</c>.
    /// </summary>
    private const string Other = """
        using System.Collections;
        using System.Net;
        using System.Text.Json.Serialization;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.AspNetCore.Mvc.ModelBinding;

        namespace Backend;

        [JsonConverter(typeof(JsonStringEnumConverter))]
        public enum Shade { [JsonStringEnumMemberName("dark-red")] DarkRed, [JsonStringEnumMemberName("pale-blue")] PaleBlue }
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
            [HttpGet("shades")] public string[] Shades([FromQuery] Dictionary<Shade, Shade>? map) => [Show.Of(map)];
            [HttpGet("tags")] public string[] TagsOf([FromQuery] Tags? map) => [Show.Of(map)];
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

    private static readonly Lazy<IReadOnlyList<EmittedFile>> OtherFiles = new(() => RecordedRequests.Generate(InlineBackend.Compile(Other)));

    private const string OtherScript = """
        import { createOtherClient, createPlainClient } from "./rest-client";
        import { adapter } from "./recorder";
        import { ok } from "./runtime/http-adapter";

        async function attempt(call: () => Promise<unknown>): Promise<void> {
            try {
                console.log("RESULT " + JSON.stringify(await call()));
            } catch (error) {
                console.log("RESULT " + JSON.stringify(error instanceof RangeError ? "RangeError: " + error.message : String(error)));
            }
        }

        async function main(): Promise<void> {
            const other = createOtherClient(adapter);
            const plain = createPlainClient(adapter);
            await attempt(() => ok(other.dow({ d: "Tuesday", s: "NotFound" })));
            await attempt(() => ok(other.days({ days: ["Monday", "Friday"] })));
            await attempt(() => ok(other.mapDow({ map: { a: "Sunday" } })));
            await attempt(() => ok(other.shades({ map: { "dark-red": "pale-blue" } })));
            await attempt(() => ok(other.tagsOf({ map: { "a]b": "1" } })));
            await attempt(() => ok(other.binder({ label: "abc" })));
            await attempt(() => ok(other.qBinder({ Text: "abc" })));
            await attempt(() => ok(other.rangeQ({ X: 1, Y: 2 })));
            await attempt(() => ok(other.rangeU({ r: "1,2" })));
            await attempt(() => ok(other.monies({ v: ["$1.5", "$2"] })));
            await attempt(() => ok(other.codes({ map: { a: ["$1", "$2"] } })));
            await attempt(() => ok(other.moneyForm({ v: ["$3"] })));
            await attempt(() => ok(other.must({ map: { a: "1" } })));
            await attempt(() => ok(plain.map({ map: {}, z: 7 })));
            await attempt(() => ok(other.must({ map: {} })));
            await attempt(() => ok(other.tagsOf({ map: { "": "1" } })));
        }

        void main();
        """;

    [TypeScriptFact]
    public async Task Framework_Enums_Other_Dictionaries_And_A_Binder_Of_Its_Own_Are_Sent()
    {
        await using var backend = await InlineBackend.HostAsync(Other);

        var results = await ReplayedResponses.RoundTripAsync(OtherFiles.Value, OtherScript, backend.Http);

        // A framework enum the model has no definition for is sent as its text, as before #290.
        // An enum key is sent by its member name (DarkRed), whatever its wire name. A class
        // derived from a dictionary is a dictionary in the client, and without [ApiController] a
        // dictionary is sent from the query. [BindRequired] on a form dictionary and an empty key
        // are refused before the request.
        // A binder of its own: without a source attribute the client takes a string (the text
        // binder reads it, the member binder does not); under [FromQuery] it sends what the
        // default binder reads, as before #290 (the member binder reads it, the text binder does
        // not). A type the backend parses itself is a string in a collection and a dictionary too.
        var actual = string.Join("\n", results.Select(r => r.GetRawText()));
        Assert.True(actual == """
            ["Tuesday NotFound"]
            ["[Monday Friday]"]
            ["{a=Sunday}"]
            ["{DarkRed=PaleBlue}"]
            ["{a]b=1}"]
            ["ABC"]
            ["NOTHING"]
            ["1,2"]
            ["null"]
            ["[$1.5 $2]"]
            ["{#a=[$1 $2]}"]
            ["[$3]"]
            ["{a=1}"]
            ["{} 7"]
            "RangeError: The dictionary 'map' must not be empty: the server refuses a request without an entry."
            "RangeError: The dictionary 'map' has an empty key, which the server cannot read."
            """, actual);
    }
}
