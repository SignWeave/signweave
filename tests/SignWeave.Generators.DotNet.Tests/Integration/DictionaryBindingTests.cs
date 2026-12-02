using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #290: how model binding reads a dictionary from the query and from a form, asked of a hosted
/// backend under <c>[ApiController]</c>: a parameter, a member of a query object and a field of a
/// form, in each wire form a client could send.
/// </summary>
public sealed class DictionaryBindingTests
{
    internal const string Backend = """
        using System.Collections;
        using Microsoft.AspNetCore.Mvc;

        namespace Backend;

        public enum Color { Red, Green }
        public class Item { public int X { get; set; } public string? Y { get; set; } public override string ToString() => $"{X}/{Y}"; }
        public class Filter { public Dictionary<string, string>? Tags { get; set; } public int Z { get; set; } }
        public class FilterInit { public Dictionary<string, string> Tags { get; set; } = new(); public int Z { get; set; } }
        public class FilterBare { public Dictionary<string, string> Tags { get; set; } = null!; public int Z { get; set; } }
        public class FilterRo { public IReadOnlyDictionary<string, string>? Tags { get; set; } public int Z { get; set; } }
        public class FilterGet { public Dictionary<string, string> Tags { get; } = new(); public int Z { get; set; } }
        public class FilterNull { public Dictionary<string, int?>? Tags { get; set; } public int Z { get; set; } }

        public static class Show
        {
            public static string Of(object? value) => value is null ? "null"
                : value is IDictionary map ? "{" + string.Join(",", map.Keys.Cast<object>().Select(k => $"{k}={Of(map[k])}").Order(StringComparer.Ordinal)) + "}"
                : value is string text ? text
                : value is IEnumerable values ? "[" + string.Join(" ", values.Cast<object>().Select(Of)) + "]"
                : value.ToString()!;
        }

        [ApiController, Route("d")]
        public class DictionariesController : ControllerBase
        {
            [HttpGet("ss")] public string Ss([FromQuery] Dictionary<string, string>? map) => Show.Of(map);
            [HttpGet("ssreq")] public string SsReq([FromQuery] Dictionary<string, string> map) => Show.Of(map);
            [HttpGet("id")] public string Id([FromQuery] IDictionary<string, string>? map) => Show.Of(map);
            [HttpGet("ro")] public string Ro([FromQuery] IReadOnlyDictionary<string, string>? map) => Show.Of(map);
            [HttpGet("si")] public string Si([FromQuery] Dictionary<string, int>? map) => Show.Of(map);
            [HttpGet("is")] public string Is([FromQuery] Dictionary<int, string>? map) => Show.Of(map);
            [HttpGet("gs")] public string Gs([FromQuery] Dictionary<Guid, string>? map) => Show.Of(map);
            [HttpGet("es")] public string Es([FromQuery] Dictionary<Color, string>? map) => Show.Of(map);
            [HttpGet("sl")] public string Sl([FromQuery] Dictionary<string, List<int>>? map) => Show.Of(map);
            [HttpGet("so")] public string So([FromQuery] Dictionary<string, Item>? map) => Show.Of(map);
            [HttpGet("named")] public string Named([FromQuery(Name = "m")] Dictionary<string, string>? map) => Show.Of(map);
            [HttpGet("two")] public string Two([FromQuery] Dictionary<string, string>? map, [FromQuery] int z) => Show.Of(map) + " " + z;
            [HttpGet("obj")] public string Obj([FromQuery] Filter f) => Show.Of(f.Tags) + " " + f.Z;
            [HttpGet("objinit")] public string ObjInit([FromQuery] FilterInit f) => Show.Of(f.Tags) + " " + f.Z;
            [HttpGet("objbare")] public string ObjBare([FromQuery] FilterBare f) => Show.Of(f.Tags) + " " + f.Z;
            [HttpGet("ssbr")] public string SsBr([FromQuery, Microsoft.AspNetCore.Mvc.ModelBinding.BindRequired] Dictionary<string, string> map) => Show.Of(map);
            [HttpGet("objro")] public string ObjRo([FromQuery] FilterRo f) => Show.Of(f.Tags) + " " + f.Z;
            [HttpGet("objget")] public string ObjGet([FromQuery] FilterGet f) => Show.Of(f.Tags) + " " + f.Z;
            [HttpGet("objnull")] public string ObjNull([FromQuery] FilterNull f) => Show.Of(f.Tags) + " " + f.Z;
            [HttpGet("items")] public string Items([FromQuery] List<Item>? items) => Show.Of(items);
            [HttpGet("pair")] public string Pair([FromQuery] KeyValuePair<string, int> pair) => $"{pair.Key}={pair.Value}";
            [HttpGet("any")] public string Any([FromQuery] object? o) => o is null ? "null" : $"{o.GetType().Name}:{o}";
            [HttpPost("form")] public string Form([FromForm] Dictionary<string, string>? map) => Show.Of(map);
            [HttpPost("formtwo")] public string FormTwo([FromForm] Dictionary<string, string>? map, [FromForm] int z) => Show.Of(map) + " " + z;
            [HttpPost("formobj")] public string FormObj([FromForm] Filter f) => Show.Of(f.Tags) + " " + f.Z;
            [HttpPost("formbare")] public string FormBare([FromForm] FilterBare f) => Show.Of(f.Tags) + " " + f.Z;
        }
        """;

    private static async Task<string> Answer(InlineBackend backend, string path, string query)
    {
        var pairs = query.Split('&', StringSplitOptions.RemoveEmptyEntries).Select(p => (Key: p[..p.IndexOf('=')], Value: p[(p.IndexOf('=') + 1)..])).ToList();
        try
        {
            using var request = path.StartsWith("form", StringComparison.Ordinal)
                ? new HttpRequestMessage(HttpMethod.Post, $"/d/{path}") { Content = Form(pairs) }
                : new HttpRequestMessage(HttpMethod.Get, $"/d/{path}" + (query.Length == 0 ? "" : "?" + query));
            using var response = await backend.Http.SendAsync(request);
            var body = await response.Content.ReadAsStringAsync();
            return response.IsSuccessStatusCode ? body : $"{(int)response.StatusCode}";
        }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException)
        {
            // The test server hands the application's exception to the caller: a 500.
            return "500 " + e.GetType().Name;
        }
    }

    // A form field's name and value are the decoded key and value of the query form.
    private static MultipartFormDataContent Form(IEnumerable<(string Key, string Value)> pairs)
    {
        var form = new MultipartFormDataContent();
        foreach (var (key, value) in pairs)
            form.Add(new StringContent(Uri.UnescapeDataString(value)), Uri.UnescapeDataString(key));
        return form;
    }

    private static readonly (string Name, string Query)[] Forms =
    [
        ("none", ""),
        ("brackets", "{p}[{k1}]={v1}&{p}[{k2}]={v2}"),
        ("indexed", "{p}[0].Key={k1}&{p}[0].Value={v1}&{p}[1].Key={k2}&{p}[1].Value={v2}"),
        ("dots", "{p}.{k1}={v1}&{p}.{k2}={v2}"),
        ("bare", "{k1}={v1}&{k2}={v2}"),
        ("bare brackets", "[{k1}]={v1}&[{k2}]={v2}"),
        ("bare indexed", "[0].Key={k1}&[0].Value={v1}&[1].Key={k2}&[1].Value={v2}"),
    ];

    private static string Fill(string form, string prefix, string k1, string v1, string k2, string v2)
        => form.Replace("{p}", prefix, StringComparison.Ordinal).Replace("{k1}", k1, StringComparison.Ordinal).Replace("{v1}", v1, StringComparison.Ordinal)
            .Replace("{k2}", k2, StringComparison.Ordinal).Replace("{v2}", v2, StringComparison.Ordinal);

    [Fact]
    public async Task How_A_Dictionary_Is_Bound()
    {
        await using var backend = await InlineBackend.HostAsync(Backend);

        var rows = new (string Path, string Prefix, string K1, string V1, string K2, string V2, string Extra)[]
        {
            ("ss", "map", "a", "1", "b", "2", ""),
            ("ssreq", "map", "a", "1", "b", "2", ""),
            ("id", "map", "a", "1", "b", "2", ""),
            ("ro", "map", "a", "1", "b", "2", ""),
            ("si", "map", "a", "1", "b", "2", ""),
            ("si", "map", "a", "x", "b", "2", ""),
            ("is", "map", "1", "a", "2", "b", ""),
            ("gs", "map", "00000000-0000-0000-0000-000000000001", "a", "00000000-0000-0000-0000-000000000002", "b", ""),
            ("es", "map", "Red", "a", "1", "b", ""),
            ("sl", "map", "a", "1", "b", "2", ""),
            ("so", "map", "a", "1", "b", "2", ""),
            ("named", "m", "a", "1", "b", "2", ""),
            ("named", "map", "a", "1", "b", "2", ""),
            ("two", "map", "a", "1", "b", "2", "&z=7"),
            ("obj", "Tags", "a", "1", "b", "2", "&Z=7"),
            ("obj", "f.Tags", "a", "1", "b", "2", "&Z=7"),
            ("objinit", "Tags", "a", "1", "b", "2", "&Z=7"),
            ("objbare", "Tags", "a", "1", "b", "2", "&Z=7"),
            ("ssbr", "map", "a", "1", "b", "2", ""),
            ("objro", "Tags", "a", "1", "b", "2", "&Z=7"),
            ("objget", "Tags", "a", "1", "b", "2", "&Z=7"),
            ("objnull", "Tags", "a", "1", "b", "", "&Z=7"),
            ("form", "map", "a", "1", "b", "2", ""),
            ("formobj", "Tags", "a", "1", "b", "2", "&Z=7"),
            ("formbare", "Tags", "a", "1", "b", "2", "&Z=7"),
        };

        var lines = new List<string>();
        foreach (var (path, prefix, k1, v1, k2, v2, extra) in rows)
        {
            var cells = new List<string>();
            foreach (var (name, form) in Forms)
            {
                var query = Fill(form, prefix, k1, v1, k2, v2) + extra;
                cells.Add($"{name} {await Answer(backend, path, query.TrimStart('&'))}");
            }
            lines.Add($"{path} {prefix} {k1}={v1}: " + string.Join(" | ", cells));
        }

        // What the table says:
        // - A parameter (Dictionary, IDictionary, any key and value of values) binds from every
        //   form, with its prefix or without. Without any key it is empty, never null, and next to
        //   another query value ("two") it takes all the other keys. [BindRequired] refuses no key.
        // - An explicit name ("named", m) is the only prefix that binds, and nothing binds bare.
        // - An IReadOnlyDictionary parameter makes the action fail (500), whatever is sent; as a
        //   member ("objro") it is never set.
        // - A member binds under its key (Tags) or behind the object's prefix (f.Tags), never bare.
        //   Without its key it is null, its initializer, or 400 where it may not be null and has
        //   no initializer ("objbare"). A member without a setter is filled in place ("objget").
        // - Objects as values ("so") bind from none of these forms: they need map[0].Value.X.
        // - A form binds as the query does. Its "none" sends an empty form, which ASP.NET Core
        //   refuses (400) whatever the action reads.
        var actual = string.Join("\n", lines);
        Assert.True(actual == """
            ss map a=1: none {} | brackets {a=1,b=2} | indexed {a=1,b=2} | dots {a=1,b=2} | bare {a=1,b=2} | bare brackets {a=1,b=2} | bare indexed {a=1,b=2}
            ssreq map a=1: none {} | brackets {a=1,b=2} | indexed {a=1,b=2} | dots {a=1,b=2} | bare {a=1,b=2} | bare brackets {a=1,b=2} | bare indexed {a=1,b=2}
            id map a=1: none {} | brackets {a=1,b=2} | indexed {a=1,b=2} | dots {a=1,b=2} | bare {a=1,b=2} | bare brackets {a=1,b=2} | bare indexed {a=1,b=2}
            ro map a=1: none 500 InvalidOperationException | brackets 500 InvalidOperationException | indexed 500 InvalidOperationException | dots 500 InvalidOperationException | bare 500 InvalidOperationException | bare brackets 500 InvalidOperationException | bare indexed 500 InvalidOperationException
            si map a=1: none {} | brackets {a=1,b=2} | indexed {a=1,b=2} | dots {a=1,b=2} | bare {a=1,b=2} | bare brackets {a=1,b=2} | bare indexed {a=1,b=2}
            si map a=x: none {} | brackets 400 | indexed 400 | dots 400 | bare 400 | bare brackets 400 | bare indexed 400
            is map 1=a: none {} | brackets {1=a,2=b} | indexed {1=a,2=b} | dots {1=a,2=b} | bare {1=a,2=b} | bare brackets {1=a,2=b} | bare indexed {1=a,2=b}
            gs map 00000000-0000-0000-0000-000000000001=a: none {} | brackets {00000000-0000-0000-0000-000000000001=a,00000000-0000-0000-0000-000000000002=b} | indexed {00000000-0000-0000-0000-000000000001=a,00000000-0000-0000-0000-000000000002=b} | dots {00000000-0000-0000-0000-000000000001=a,00000000-0000-0000-0000-000000000002=b} | bare {00000000-0000-0000-0000-000000000001=a,00000000-0000-0000-0000-000000000002=b} | bare brackets {00000000-0000-0000-0000-000000000001=a,00000000-0000-0000-0000-000000000002=b} | bare indexed {00000000-0000-0000-0000-000000000001=a,00000000-0000-0000-0000-000000000002=b}
            es map Red=a: none {} | brackets {Green=b,Red=a} | indexed {Green=b,Red=a} | dots {Green=b,Red=a} | bare {Green=b,Red=a} | bare brackets {Green=b,Red=a} | bare indexed {Green=b,Red=a}
            sl map a=1: none {} | brackets {a=[1],b=[2]} | indexed {a=[1],b=[2]} | dots {a=[1],b=[2]} | bare {a=[1],b=[2]} | bare brackets {a=[1],b=[2]} | bare indexed {a=[1],b=[2]}
            so map a=1: none {} | brackets {a=null,b=null} | indexed 400 | dots {a=null,b=null} | bare {a=null,b=null} | bare brackets {a=null,b=null} | bare indexed 400
            named m a=1: none {} | brackets {a=1,b=2} | indexed {a=1,b=2} | dots {a=1,b=2} | bare {} | bare brackets {} | bare indexed {}
            named map a=1: none {} | brackets {} | indexed {} | dots {} | bare {} | bare brackets {} | bare indexed {}
            two map a=1: none {z=7} 7 | brackets {a=1,b=2} 7 | indexed {a=1,b=2} 7 | dots {a=1,b=2} 7 | bare {a=1,b=2,z=7} 7 | bare brackets {a=1,b=2,z=7} 7 | bare indexed {a=1,b=2} 7
            obj Tags a=1: none null 7 | brackets {a=1,b=2} 7 | indexed {a=1,b=2} 7 | dots {a=1,b=2} 7 | bare null 7 | bare brackets null 7 | bare indexed null 7
            obj f.Tags a=1: none null 7 | brackets {a=1,b=2} 0 | indexed {a=1,b=2} 0 | dots {a=1,b=2} 0 | bare null 7 | bare brackets null 7 | bare indexed null 7
            objinit Tags a=1: none {} 7 | brackets {a=1,b=2} 7 | indexed {a=1,b=2} 7 | dots {a=1,b=2} 7 | bare {} 7 | bare brackets {} 7 | bare indexed {} 7
            objbare Tags a=1: none 400 | brackets {a=1,b=2} 7 | indexed {a=1,b=2} 7 | dots {a=1,b=2} 7 | bare 400 | bare brackets 400 | bare indexed 400
            ssbr map a=1: none 400 | brackets {a=1,b=2} | indexed {a=1,b=2} | dots {a=1,b=2} | bare {a=1,b=2} | bare brackets {a=1,b=2} | bare indexed {a=1,b=2}
            objro Tags a=1: none null 7 | brackets null 7 | indexed null 7 | dots null 7 | bare null 7 | bare brackets null 7 | bare indexed null 7
            objget Tags a=1: none {} 7 | brackets {a=1,b=2} 7 | indexed {a=1,b=2} 7 | dots {a=1,b=2} 7 | bare {} 7 | bare brackets {} 7 | bare indexed {} 7
            objnull Tags a=1: none null 7 | brackets {a=1,b=null} 7 | indexed {a=1,b=null} 7 | dots {a=1,b=null} 7 | bare null 7 | bare brackets null 7 | bare indexed null 7
            form map a=1: none 400 | brackets {a=1,b=2} | indexed {a=1,b=2} | dots {a=1,b=2} | bare {a=1,b=2} | bare brackets {a=1,b=2} | bare indexed {a=1,b=2}
            formobj Tags a=1: none null 7 | brackets {a=1,b=2} 7 | indexed {a=1,b=2} 7 | dots {a=1,b=2} 7 | bare null 7 | bare brackets null 7 | bare indexed null 7
            formbare Tags a=1: none 400 | brackets {a=1,b=2} 7 | indexed {a=1,b=2} 7 | dots {a=1,b=2} 7 | bare 400 | bare brackets 400 | bare indexed 400
            """, actual);
    }

    [Fact]
    public async Task Which_Keys_Each_Form_Carries()
    {
        await using var backend = await InlineBackend.HostAsync(Backend);

        var lines = new List<string>();
        foreach (var key in new[] { "a]b", "a[b", "a.b", "a=b", "a&b", "a b", "a%b", "ä€", "", "0", "[0]" })
        {
            var escaped = Uri.EscapeDataString(key);
            var cells = new List<string>();
            foreach (var (name, form) in Forms.Where(f => f.Name is "brackets" or "indexed"))
            {
                foreach (var path in new[] { "ss", "form" })
                    cells.Add($"{name} {path} {await Answer(backend, path, Fill(form, "map", escaped, "1", "z", "2"))}");
            }
            lines.Add($"'{key}': " + string.Join(" | ", cells));
        }

        // Lists as values, and objects as values.
        foreach (var query in new[]
        {
            "map[a]=1&map[a]=2", "map[a][0]=1&map[a][1]=2", "map[0].Key=a&map[0].Value=1&map[0].Value=2", "map[0].Key=a&map[0].Value[0]=1&map[0].Value[1]=2",
        })
            lines.Add($"sl {query}: {await Answer(backend, "sl", query)}");
        foreach (var query in new[] { "map[a].X=1&map[a].Y=y", "map[0].Key=a&map[0].Value.X=1&map[0].Value.Y=y" })
            lines.Add($"so {query}: {await Answer(backend, "so", query)}");

        // Siblings: a list of objects and a key-value pair as the parameter.
        foreach (var query in new[] { "items[0].X=1&items[0].Y=y", "items=1", "X=1&Y=y" })
            lines.Add($"items {query}: {await Answer(backend, "items", query)}");
        foreach (var query in new[] { "pair.Key=a&pair.Value=1", "Key=a&Value=1", "pair=a" })
            lines.Add($"pair {query}: {await Answer(backend, "pair", query)}");
        foreach (var query in new[] { "o=abc", "" })
            lines.Add($"any {query}: {await Answer(backend, "any", query)}");

        // An empty dictionary, and a key without a value.
        foreach (var query in new[] { "map=", "map[a]=", "map[0].Key=a", "map[0].Key=a&map[0].Value=", "map=&map[0].Key=a&map[0].Value=1", "map=x" })
            lines.Add($"ss {query}: {await Answer(backend, "ss", query)}");
        foreach (var (path, query) in new[]
        {
            ("two", "map=&z=7"), ("formtwo", "z=7"), ("formtwo", "map=&z=7"), ("ssbr", "map="), ("named", "m=&a=1"), ("si", "map="), ("sl", "map="), ("form", "map=&z=7"),
            ("obj", "Tags=&Z=7"), ("objinit", "Tags=&Z=7"), ("objbare", "Tags=&Z=7"), ("formobj", "Tags=&Z=7"), ("formbare", "Tags=&Z=7"),
            ("obj", "Z=7&Tags[0].Key=a&Tags[0].Value=1&Tags[2].Key=b&Tags[2].Value=2"),
            ("obj", "Z=7&Tags[1].Key=a&Tags[1].Value=1"),
            ("ss", "map[0].Key=a&map[0].Value=1&map[1].Key=a&map[1].Value=2"),
            ("ss", "map[0].Key=a&map[0].Value=1&map[1].Key=A&map[1].Value=2"),
            ("ss", "MAP[0].KEY=a&Map[0].value=1"),
            ("sl", "map[0].Key=a"), ("sl", "map[0].Key=a&map[0].Value="), ("sl", "map[0].Key=a&map[0].Value=&map[1].Key=b&map[1].Value=2"),
            ("objnull", "Z=7&Tags[0].Key=a&Tags[0].Value="),
        })
            lines.Add($"{path} {query}: {await Answer(backend, path, query)}");

        // What the table says:
        // - Brackets lose a key with ] in it ('a]b' arrives as 'a'); numbered pairs carry every
        //   key but the empty one, which makes the action fail (500).
        // - A collection as a value repeats Value; an empty one is refused (400).
        // - map= is an empty dictionary, also where no key is refused ("objbare", "formbare"),
        //   but not under [BindRequired]. Next to numbered pairs it breaks them.
        // - Numbered pairs stop at the first gap in the numbers; keys are read without regard to case.
        // - A list of objects needs items[0].X; object binds an empty object whatever is sent.
        var actual = string.Join("\n", lines);
        Assert.True(actual == """
            'a]b': brackets ss {a=null,z=2} | brackets form {a=null,z=2} | indexed ss {a]b=1,z=2} | indexed form {a]b=1,z=2}
            'a[b': brackets ss {a[b=1,z=2} | brackets form {a[b=1,z=2} | indexed ss {a[b=1,z=2} | indexed form {a[b=1,z=2}
            'a.b': brackets ss {a.b=1,z=2} | brackets form {a.b=1,z=2} | indexed ss {a.b=1,z=2} | indexed form {a.b=1,z=2}
            'a=b': brackets ss {a=b=1,z=2} | brackets form {a=b=1,z=2} | indexed ss {a=b=1,z=2} | indexed form {a=b=1,z=2}
            'a&b': brackets ss {a&b=1,z=2} | brackets form {a&b=1,z=2} | indexed ss {a&b=1,z=2} | indexed form {a&b=1,z=2}
            'a b': brackets ss {a b=1,z=2} | brackets form {a b=1,z=2} | indexed ss {a b=1,z=2} | indexed form {a b=1,z=2}
            'a%b': brackets ss {a%b=1,z=2} | brackets form {a%b=1,z=2} | indexed ss {a%b=1,z=2} | indexed form {a%b=1,z=2}
            'ä€': brackets ss {z=2,ä€=1} | brackets form {z=2,ä€=1} | indexed ss {z=2,ä€=1} | indexed form {z=2,ä€=1}
            '': brackets ss {=1,z=2} | brackets form {=1,z=2} | indexed ss 500 ArgumentNullException | indexed form 500 ArgumentNullException
            '0': brackets ss {0=1,z=2} | brackets form {0=1,z=2} | indexed ss {0=1,z=2} | indexed form {0=1,z=2}
            '[0]': brackets ss {[0=null,z=2} | brackets form {[0=null,z=2} | indexed ss {[0]=1,z=2} | indexed form {[0]=1,z=2}
            sl map[a]=1&map[a]=2: {a=[1 2]}
            sl map[a][0]=1&map[a][1]=2: {a=[1 2]}
            sl map[0].Key=a&map[0].Value=1&map[0].Value=2: {a=[1 2]}
            sl map[0].Key=a&map[0].Value[0]=1&map[0].Value[1]=2: {a=[1 2]}
            so map[a].X=1&map[a].Y=y: {a=1/y}
            so map[0].Key=a&map[0].Value.X=1&map[0].Value.Y=y: {a=1/y}
            items items[0].X=1&items[0].Y=y: [1/y]
            items items=1: []
            items X=1&Y=y: []
            pair pair.Key=a&pair.Value=1: a=1
            pair Key=a&Value=1: a=1
            pair pair=a: =0
            any o=abc: Object:System.Object
            any : Object:System.Object
            ss map=: {}
            ss map[a]=: {a=null}
            ss map[0].Key=a: 400
            ss map[0].Key=a&map[0].Value=: {a=null}
            ss map=&map[0].Key=a&map[0].Value=1: {0=null}
            ss map=x: {}
            two map=&z=7: {} 7
            formtwo z=7: {z=7} 7
            formtwo map=&z=7: {} 7
            ssbr map=: 400
            named m=&a=1: {}
            si map=: {}
            sl map=: {}
            form map=&z=7: {}
            obj Tags=&Z=7: {} 7
            objinit Tags=&Z=7: {} 7
            objbare Tags=&Z=7: {} 7
            formobj Tags=&Z=7: {} 7
            formbare Tags=&Z=7: {} 7
            obj Z=7&Tags[0].Key=a&Tags[0].Value=1&Tags[2].Key=b&Tags[2].Value=2: {a=1} 7
            obj Z=7&Tags[1].Key=a&Tags[1].Value=1: {1=null} 7
            ss map[0].Key=a&map[0].Value=1&map[1].Key=a&map[1].Value=2: 500 ArgumentException
            ss map[0].Key=a&map[0].Value=1&map[1].Key=A&map[1].Value=2: {A=2,a=1}
            ss MAP[0].KEY=a&Map[0].value=1: {a=1}
            sl map[0].Key=a: 400
            sl map[0].Key=a&map[0].Value=: 400
            sl map[0].Key=a&map[0].Value=&map[1].Key=b&map[1].Value=2: 400
            objnull Z=7&Tags[0].Key=a&Tags[0].Value=: {a=null} 7
            """, actual);
    }

    internal const string More = """
        using System.Collections;
        using System.Net;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.AspNetCore.Mvc.ModelBinding;

        namespace Backend;

        public class Tags : Dictionary<string, string> { }
        public class FilterBr { [BindRequired] public Dictionary<string, string>? Tags { get; set; } public int Z { get; set; } }
        public class Label { public string? Text; }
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

        [ApiController, Route("m")]
        public class MoreController : ControllerBase
        {
            [HttpGet("tags")] public string TagsOf([FromQuery] Tags? map) => Show.Of(map);
            [HttpGet("sorted")] public string Sorted([FromQuery] SortedDictionary<string, string>? map) => Show.Of(map);
            [HttpGet("dow")] public string Dow([FromQuery] DayOfWeek d, [FromQuery] HttpStatusCode? s) => $"{d} {Show.Of(s)}";
            [HttpGet("days")] public string Days([FromQuery] List<DayOfWeek>? days) => Show.Of(days);
            [HttpGet("mapdow")] public string MapDow([FromQuery] Dictionary<string, DayOfWeek>? map) => Show.Of(map);
            [HttpGet("binder")] public string Binder([ModelBinder(typeof(UpperBinder))] Label label) => label.Text ?? "null";
            [HttpGet("qbinder")] public string QBinder([FromQuery, ModelBinder(typeof(UpperBinder))] Label label) => label.Text ?? "null";
            [HttpPost("formbr")] public string FormBr([FromForm, BindRequired] Dictionary<string, string> map) => Show.Of(map);
            [HttpGet("objbr")] public string ObjBr([FromQuery] FilterBr f) => Show.Of(f.Tags) + " " + f.Z;
            [HttpPost("formobjbr")] public string FormObjBr([FromForm] FilterBr f) => Show.Of(f.Tags) + " " + f.Z;
        }

        [Route("p")]
        public class PlainController : Controller
        {
            [HttpGet("map")] public string Map(Dictionary<string, string>? map) => Show.Of(map);
            [HttpGet("two")] public string Two(Dictionary<string, string>? map, int z) => Show.Of(map) + " " + z;
        }
        """;

    [Fact]
    public async Task How_Other_Dictionaries_Framework_Enums_And_A_Binder_Of_Its_Own_Are_Bound()
    {
        await using var backend = await InlineBackend.HostAsync(More);

        async Task<string> Ask(string method, string url)
        {
            try
            {
                using var request = new HttpRequestMessage(new HttpMethod(method), url);
                if (method == "POST")
                {
                    var form = new MultipartFormDataContent { { new StringContent("1"), "unused" } };
                    var query = url.Contains('?', StringComparison.Ordinal) ? url[(url.IndexOf('?', StringComparison.Ordinal) + 1)..] : "";
                    foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
                        form.Add(new StringContent(pair[(pair.IndexOf('=') + 1)..]), pair[..pair.IndexOf('=')]);
                    request.RequestUri = new Uri(url.Split('?')[0], UriKind.Relative);
                    request.Content = form;
                }
                using var response = await backend.Http.SendAsync(request);
                return response.IsSuccessStatusCode ? await response.Content.ReadAsStringAsync() : $"{(int)response.StatusCode}";
            }
            catch (Exception e) when (e is InvalidOperationException or ArgumentException)
            {
                return "500 " + e.GetType().Name;
            }
        }

        var lines = new List<string>();
        foreach (var (method, url) in new[]
        {
            ("GET", "/m/tags?map[0].Key=a&map[0].Value=1"), ("GET", "/m/tags?map="), ("GET", "/m/tags"),
            ("GET", "/m/sorted?map[0].Key=b&map[0].Value=1&map[1].Key=a&map[1].Value=2"), ("GET", "/m/sorted?map="),
            ("GET", "/m/dow?d=Tuesday&s=NotFound"), ("GET", "/m/dow?d=2&s=404"), ("GET", "/m/days?days=Monday&days=Friday"),
            ("GET", "/m/mapdow?map[0].Key=a&map[0].Value=Sunday"),
            ("GET", "/m/binder?label=abc"), ("GET", "/m/binder?Text=abc"), ("GET", "/m/qbinder?label=abc"), ("GET", "/m/qbinder?Text=abc"),
            ("POST", "/m/formbr?map="), ("POST", "/m/formbr?map[0].Key=a&map[0].Value=1"),
            ("GET", "/m/objbr?Z=7"), ("GET", "/m/objbr?Tags=&Z=7"), ("POST", "/m/formobjbr?Z=7"), ("POST", "/m/formobjbr?Tags=&Z=7"),
            ("GET", "/p/map?map[0].Key=a&map[0].Value=1"), ("GET", "/p/map?map="), ("GET", "/p/map"), ("GET", "/p/two?z=7"), ("GET", "/p/two?map=&z=7"),
        })
            lines.Add($"{method} {url}: {await Ask(method, url)}");

        // A class derived from Dictionary<,> and a SortedDictionary<,> bind like a Dictionary<,>.
        // Framework enums bind by name and by number. A binder of its own reads the parameter's
        // name, with and without [FromQuery]. [BindRequired] on a form dictionary parameter
        // refuses map=; on a member it refuses no key and accepts Tags=.
        // Without [ApiController] a dictionary without a source binds from the query as one with
        // [FromQuery] does, the other keys of the query included.
        var actual = string.Join("\n", lines);
        Assert.True(actual == """
            GET /m/tags?map[0].Key=a&map[0].Value=1: {a=1}
            GET /m/tags?map=: {}
            GET /m/tags: {}
            GET /m/sorted?map[0].Key=b&map[0].Value=1&map[1].Key=a&map[1].Value=2: {a=2,b=1}
            GET /m/sorted?map=: {}
            GET /m/dow?d=Tuesday&s=NotFound: Tuesday NotFound
            GET /m/dow?d=2&s=404: Tuesday NotFound
            GET /m/days?days=Monday&days=Friday: [Monday Friday]
            GET /m/mapdow?map[0].Key=a&map[0].Value=Sunday: {a=Sunday}
            GET /m/binder?label=abc: ABC
            GET /m/binder?Text=abc: NOTHING
            GET /m/qbinder?label=abc: ABC
            GET /m/qbinder?Text=abc: NOTHING
            POST /m/formbr?map=: 400
            POST /m/formbr?map[0].Key=a&map[0].Value=1: {a=1}
            GET /m/objbr?Z=7: 400
            GET /m/objbr?Tags=&Z=7: {} 7
            POST /m/formobjbr?Z=7: 400
            POST /m/formobjbr?Tags=&Z=7: {} 7
            GET /p/map?map[0].Key=a&map[0].Value=1: {a=1}
            GET /p/map?map=: {}
            GET /p/map: {}
            GET /p/two?z=7: {z=7} 7
            GET /p/two?map=&z=7: {} 7
            """, actual);
    }
}
