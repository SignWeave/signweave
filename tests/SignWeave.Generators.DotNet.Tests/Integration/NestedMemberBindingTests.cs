using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #294: how model binding reads the members of an object inside a query object or a form, asked
/// of a hosted backend under <c>[ApiController]</c>: the keys of a nested object, a type that
/// parses itself, and which objects with an initializer the server refuses without any key.
/// </summary>
public sealed class NestedMemberBindingTests
{
    private const string Backend = """
        using System.ComponentModel;
        using System.Diagnostics.CodeAnalysis;
        using System.Globalization;
        using System.ComponentModel.DataAnnotations;
        using System.Runtime.Serialization;
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.AspNetCore.Mvc.ModelBinding;
        using Microsoft.Extensions.DependencyInjection;

        namespace Backend;

        public readonly record struct Rng(int Lo, int Hi) : IParsable<Rng>
        {
            public static Rng Parse(string s, IFormatProvider? provider) => TryParse(s, provider, out var r) ? r : throw new FormatException();
            public static bool TryParse([NotNullWhen(true)] string? s, IFormatProvider? provider, out Rng result)
            {
                result = default;
                if (s?.Split(',') is not [var lo, var hi] || !int.TryParse(lo, out var l) || !int.TryParse(hi, out var h))
                    return false;
                result = new Rng(l, h);
                return true;
            }
            public override string ToString() => $"{Lo}..{Hi}";
        }

        public sealed class Deep { public int Y { get; set; } }
        public sealed class Inner { public int X { get; set; } public List<int>? Items { get; set; } public Deep? Deep { get; set; } }
        public sealed class Node { public int V { get; set; } public Node? Next { get; set; } public override string ToString() => V + (Next is null ? "" : ">" + Next); }

        public sealed class Holder
        {
            public Inner In { get; set; } = new();
            public Node? Node { get; set; }
            public Rng R { get; set; }
            public List<Rng>? RL { get; set; }
            public override string ToString()
                => $"{In.X} [{string.Join(" ", In.Items ?? [])}] {In.Deep?.Y.ToString() ?? "null"} {Node?.ToString() ?? "null"} {R} [{string.Join(" ", RL ?? [])}]";
        }

        public sealed class Req { public string Name { get; set; } public int Count { get; set; } }
        public sealed class ReqB { [BindRequired] public int B { get; set; } public int? C { get; set; } }
        public sealed class ReqA { [Required] public int? N { get; set; } }
        public sealed class ReqR { public required string R { get; set; } }
        public sealed class ReqI { public string Name { get; set; } = "x"; }
        public sealed class Mid { public Req Leaf { get; set; } = new(); }
        public sealed record RecInner(string Name, int Count);

        public sealed class WithNew { public Req In { get; set; } = new(); }
        public sealed class WithNullable { public Req? In { get; set; } }
        public sealed class WithoutInit { public Req In { get; set; } }
        public sealed class WithBindRequired { public ReqB In { get; set; } = new(); }
        public sealed class WithRequiredAttribute { public ReqA In { get; set; } = new(); }
        public sealed class WithRequiredModifier { public ReqR In { get; set; } = new() { R = "" }; }
        public sealed class WithInitialized { public ReqI In { get; set; } = new(); }
        public sealed class WithDeep { public Mid M { get; set; } = new(); }
        public sealed class WithRecord { public RecInner In { get; set; } = new("a", 1); }
        public sealed class WithNullableNew { public Req? In { get; set; } = new(); }
        public sealed class WithGetterOnly { public Req In { get; } = new(); }

        // The prefix of a form's DTO, and the names of its members.
        public sealed class Filter { public int Min { get; set; } }
        public sealed class Report { public Filter Filter { get; set; } = new(); public int Year { get; set; } }
        public sealed class Clash { public int Filter { get; set; } public int Year { get; set; } }
        public sealed class Level2 { public int Filter { get; set; } }
        public sealed class Deeper { public Level2 In { get; set; } = new(); public int Year { get; set; } }
        public sealed class FileReport { public IFormFile? Filter { get; set; } public int Year { get; set; } }
        public sealed class Named { [FromForm(Name = "a")] public int? A1 { get; set; } [ModelBinder(Name = "b")] public int? B1 { get; set; } [BindProperty(Name = "c")] public int? C1 { get; set; } [FromQuery(Name = "d")] public int? D1 { get; set; } }
        public sealed class NamedHolder { [FromForm(Name = "inner")] public Named In { get; set; } = new(); }
        public sealed class Doc { public IFormFile? File { get; set; } public List<IFormFile>? Files { get; set; } }
        public sealed class DocHolder { public Doc In { get; set; } = new(); }
        [Flags] public enum Access { None = 0, Read = 1, Write = 2 }
        public enum Level { [EnumMember(Value = "lo")] Low = 1, High = 2 }
        public sealed class Levels { public Access A { get; set; } public Level L { get; set; } }
        public sealed class LevelsHolder { public Levels In { get; set; } = new(); }
        public sealed class PointBinder : IModelBinder
        {
            public Task BindModelAsync(ModelBindingContext context)
            {
                if (context.ValueProvider.GetValue(context.ModelName).FirstValue is { } text)
                    context.Result = int.TryParse(text, out var x) ? ModelBindingResult.Success(new Point { X = x }) : ModelBindingResult.Failed();
                return Task.CompletedTask;
            }
        }
        [ModelBinder(typeof(PointBinder))] public sealed class Point { public int X { get; set; } }
        public sealed class PointHolder { public Point? In { get; set; } }

        // An explicit empty name, a member that only starts with the parameter's name, and a
        // binder of its own, on the type or registered through a provider.
        public sealed class NameDto { public string? Name { get; set; } public int X { get; set; } }
        public sealed class ModeDto { public string? FilterMode { get; set; } public int X { get; set; } }
        public sealed class ValueBinder<T> : IModelBinder where T : IValue, new()
        {
            public Task BindModelAsync(ModelBindingContext context)
            {
                if (context.ValueProvider.GetValue(context.ModelName).FirstValue is { } text && int.TryParse(text, out var v))
                    context.Result = ModelBindingResult.Success(new T { V = v });
                return Task.CompletedTask;
            }
        }
        public interface IValue { int V { get; set; } }
        [ModelBinder(typeof(ValueBinder<Bound>))] public sealed class Bound : IValue { public int V { get; set; } }
        public sealed class Provided : IValue { public int V { get; set; } }
        public sealed class SingleV { public int V { get; set; } }
        public sealed class ProvidedBinderProvider : IModelBinderProvider
        {
            public IModelBinder? GetBinder(ModelBinderProviderContext context)
                => context.Metadata.ModelType == typeof(Provided) ? new ValueBinder<Provided>() : null;
        }
        public static class Startup
        {
            public static void Configure(IServiceCollection services)
                => services.Configure<MvcOptions>(o => o.ModelBinderProviders.Insert(0, new ProvidedBinderProvider()));
        }

        [ApiController, Route("n")]
        public class NestController : ControllerBase
        {
            [HttpGet("q")] public string Q([FromQuery] Holder o) => o.ToString();
            [HttpPost("f")] public string F([FromForm] Holder o) => o.ToString();
            [HttpGet("new")] public string QNew([FromQuery] WithNew o) => "ok";
            [HttpPost("new")] public string FNew([FromForm] WithNew o) => "ok";
            [HttpGet("nullable")] public string QNullable([FromQuery] WithNullable o) => "ok";
            [HttpGet("noinit")] public string QWithoutInit([FromQuery] WithoutInit o) => "ok";
            [HttpGet("bindrequired")] public string QBindRequired([FromQuery] WithBindRequired o) => "ok";
            [HttpGet("requiredattribute")] public string QRequiredAttribute([FromQuery] WithRequiredAttribute o) => "ok";
            [HttpGet("requiredmodifier")] public string QRequiredModifier([FromQuery] WithRequiredModifier o) => "ok";
            [HttpGet("initialized")] public string QInitialized([FromQuery] WithInitialized o) => "ok";
            [HttpGet("deep")] public string QDeep([FromQuery] WithDeep o) => "ok";
            [HttpPost("deep")] public string FDeep([FromForm] WithDeep o) => "ok";
            [HttpGet("record")] public string QRecord([FromQuery] WithRecord o) => "ok";
            [HttpGet("nullablenew")] public string QNullableNew([FromQuery] WithNullableNew o) => "ok";
            [HttpPost("nullablenew")] public string FNullableNew([FromForm] WithNullableNew o) => "ok";
            [HttpPost("getteronly")] public string FGetterOnly([FromForm] WithGetterOnly o) => o.In.Name;
            [HttpPost("report")] public string FReport([FromForm] Report filter) => $"{filter.Filter.Min} {filter.Year}";
            [HttpPost("clash")] public string FClash([FromForm] Clash filter) => $"{filter.Filter} {filter.Year}";
            [HttpPost("deeper")] public string FDeeper([FromForm] Deeper filter) => $"{filter.In.Filter} {filter.Year}";
            [HttpPost("filereport")] public string FFileReport([FromForm] FileReport filter) => $"{filter.Filter?.FileName ?? "null"} {filter.Year}";
            [HttpPost("named")] public string FNamed([FromForm(Name = "p")] Report report) => $"{report.Filter.Min} {report.Year}";
            [HttpPost("bound")] public string FBound([FromForm, Bind(Prefix = "p")] Report report) => $"{report.Filter.Min} {report.Year}";
            [HttpPost("binder")] public string FBinder([FromForm, ModelBinder(Name = "p")] Report report) => $"{report.Filter.Min} {report.Year}";
            [HttpPost("names")] public string FNames([FromForm] NamedHolder o) => $"{o.In.A1} {o.In.B1} {o.In.C1} {o.In.D1}";
            [HttpPost("docs")] public string FDocs([FromForm] DocHolder o) => $"{o.In.File?.FileName ?? "null"} [{string.Join(" ", o.In.Files?.Select(f => f.FileName) ?? [])}]";
            [HttpPost("levels")] public string FLevels([FromForm] LevelsHolder o) => $"{o.In.A} {o.In.L}";
            [HttpPost("point")] public string FPoint([FromForm] PointHolder o) => o.In?.X.ToString() ?? "null";
            [HttpPost("scalar")] public string FScalar([FromForm] NameDto name) => $"{name.Name ?? "null"} {name.X}";
            [HttpPost("emptyname")] public string FEmptyName([FromForm(Name = "")] NameDto name) => $"{name.Name ?? "null"} {name.X}";
            [HttpPost("emptyprefix")] public string FEmptyPrefix([FromForm, Bind(Prefix = "")] NameDto name) => $"{name.Name ?? "null"} {name.X}";
            [HttpGet("emptyname")] public string QEmptyName([FromQuery(Name = "")] NameDto name) => $"{name.Name ?? "null"} {name.X}";
            [HttpPost("mode")] public string FMode([FromForm] ModeDto filter) => $"{filter.FilterMode ?? "null"} {filter.X}";
            [HttpPost("boundtype")] public string FBoundType([FromForm] Bound v) => v?.V.ToString() ?? "null";
            [HttpPost("provided")] public string FProvided([FromForm] Provided v) => v?.V.ToString() ?? "null";
            [HttpPost("single")] public string FSingle([FromForm] SingleV v) => v?.V.ToString() ?? "null";
        }
        """;

    private static async Task<string> Answer(InlineBackend backend, string method, string path, params (string Key, string Value)[] pairs)
    {
        using var request = method == "GET"
            ? new HttpRequestMessage(HttpMethod.Get, path + "?" + string.Join("&", pairs.Select(p => Uri.EscapeDataString(p.Key) + "=" + Uri.EscapeDataString(p.Value))))
            : new HttpRequestMessage(HttpMethod.Post, path) { Content = Form(pairs) };
        using var response = await backend.Http.SendAsync(request);
        return response.IsSuccessStatusCode ? await response.Content.ReadAsStringAsync() : $"{(int)response.StatusCode}";
    }

    private static HttpContent Form(IEnumerable<(string Key, string Value)> pairs, IEnumerable<(string Key, string FileName)>? files = null)
    {
        var form = new MultipartFormDataContent();
        foreach (var (key, value) in pairs)
            form.Add(new StringContent(value), key);
        foreach (var (key, fileName) in files ?? [])
            form.Add(new ByteArrayContent([1, 2, 3]), key, fileName);
        // ASP.NET Core refuses a multipart form without a part; an empty urlencoded one it reads.
        return form.Any() ? form : new FormUrlEncodedContent([]);
    }

    /// <summary>The answer to a multipart form with files, or the status code.</summary>
    private static async Task<string> AnswerWithFiles(InlineBackend backend, string path, (string Key, string FileName)[] files, params (string Key, string Value)[] pairs)
    {
        using var response = await backend.Http.PostAsync(path, Form(pairs, files));
        return response.IsSuccessStatusCode ? await response.Content.ReadAsStringAsync() : $"{(int)response.StatusCode}";
    }

    [Fact]
    public async Task A_Nested_Object_Is_Read_From_Dotted_Keys_And_A_Parsed_Type_From_One_Text()
    {
        await using var backend = await InlineBackend.HostAsync(Backend);
        (string, string)[] keys = [("In.X", "7"), ("In.Items", "1"), ("In.Items", "2"), ("In.Deep.Y", "3"), ("Node.V", "1"), ("Node.Next.V", "2"), ("Node.Next.Next.V", "3"), ("R", "1,2"), ("RL", "1,2"), ("RL", "5,6")];

        string[] lines =
        [
            await Answer(backend, "GET", "/n/q", keys),
            await Answer(backend, "POST", "/n/f", keys),
            // The keys are read without regard to case, and a list also from numbered keys.
            await Answer(backend, "POST", "/n/f", ("in.x", "8"), ("in.items[0]", "4"), ("in.items[1]", "5")),
            // A type that parses itself is read from its text only, never member by member.
            await Answer(backend, "GET", "/n/q", ("R.Lo", "1"), ("R.Hi", "2")),
            await Answer(backend, "GET", "/n/q", ("R", "bad")),
        ];

        Assert.Equal(
            [
                "7 [1 2] 3 1>2>3 1..2 [1..2 5..6]",
                "7 [1 2] 3 1>2>3 1..2 [1..2 5..6]",
                "8 [4 5] null null 0..0 []",
                "0 [] null null 0..0 []",
                "400",
            ],
            lines);
    }

    [Fact]
    public async Task An_Object_Created_By_Its_Initializer_Is_Refused_Without_A_Key_The_Server_Demands_In_It()
    {
        await using var backend = await InlineBackend.HostAsync(Backend);

        string[] lines =
        [
            // = new() of a type with a member the server demands: refused without the key, also
            // where the object's other members are there, in a query and in a form.
            await Answer(backend, "GET", "/n/new"),
            await Answer(backend, "GET", "/n/new", ("In.Count", "1")),
            await Answer(backend, "GET", "/n/new", ("In.Name", "a")),
            await Answer(backend, "POST", "/n/new"),
            await Answer(backend, "POST", "/n/new", ("In.Name", "a")),
            // Two levels down, the same.
            await Answer(backend, "GET", "/n/deep"),
            await Answer(backend, "POST", "/n/deep"),
            await Answer(backend, "GET", "/n/deep", ("M.Leaf.Name", "a")),
            // A nullable member is null without a key; with one of its keys it is created, and
            // then its demanded member is refused.
            await Answer(backend, "GET", "/n/nullable"),
            await Answer(backend, "GET", "/n/nullable", ("In.Count", "1")),
            // Without an initializer the object itself is demanded (#274).
            await Answer(backend, "GET", "/n/noinit"),
            // [BindRequired] and the required modifier do not demand a key without any key under
            // the object; [Required] on a member that is null does.
            await Answer(backend, "GET", "/n/bindrequired"),
            await Answer(backend, "GET", "/n/bindrequired", ("In.C", "1")),
            await Answer(backend, "GET", "/n/requiredmodifier"),
            await Answer(backend, "GET", "/n/requiredattribute"),
            // A member with a value of its own, and a record created with arguments, demand nothing.
            await Answer(backend, "GET", "/n/initialized"),
            await Answer(backend, "GET", "/n/record"),
            await Answer(backend, "GET", "/n/record", ("In.Count", "1")),
        ];

        Assert.Equal(
            ["400", "400", "ok", "400", "ok", "400", "400", "ok", "ok", "400", "400", "ok", "400", "ok", "400", "ok", "ok", "400"],
            lines);
    }

    [Fact]
    public async Task An_Object_Its_Initializer_Creates_Is_Demanded_Also_Where_It_Admits_Null_Or_Has_No_Setter()
    {
        await using var backend = await InlineBackend.HostAsync(Backend);

        string[] lines =
        [
            // Req? In = new(): the object exists, so its member is demanded, in a query and a form.
            await Answer(backend, "GET", "/n/nullablenew"),
            await Answer(backend, "POST", "/n/nullablenew"),
            await Answer(backend, "POST", "/n/nullablenew", ("In.Name", "a")),
            // Req In { get; } = new(): the binder sets the members of the object it finds.
            await Answer(backend, "POST", "/n/getteronly"),
            await Answer(backend, "POST", "/n/getteronly", ("In.Name", "a")),
        ];

        Assert.Equal(["400", "400", "ok", "400", "a"], lines);
    }

    [Fact]
    public async Task A_Forms_DTO_Is_Read_Behind_Its_Parameters_Name_Once_A_Key_Is_Under_It()
    {
        await using var backend = await InlineBackend.HostAsync(Backend);

        string[] lines =
        [
            // A key under the parameter's name (filter.min, filter[0], any case) or equal to it:
            // every member is read behind that name, and none without.
            await Answer(backend, "POST", "/n/report", ("filter.min", "5"), ("year", "2024")),
            await Answer(backend, "POST", "/n/report", ("Filter[0]", "5"), ("year", "2024")),
            await Answer(backend, "POST", "/n/report", ("filter.filter.min", "5"), ("filter.year", "2024")),
            await Answer(backend, "POST", "/n/clash", ("filter", "3"), ("year", "2024")),
            await Answer(backend, "POST", "/n/clash", ("filter.filter", "3"), ("filter.year", "2024")),
            // The name deeper down is no key under it; a file part does not count.
            await Answer(backend, "POST", "/n/deeper", ("in.filter", "3"), ("year", "2024")),
            await AnswerWithFiles(backend, "/n/filereport", [("filter", "a.txt")], ("year", "2024")),
            await AnswerWithFiles(backend, "/n/filereport", [("filter.filter", "a.txt")], ("filter.year", "2024")),
            // An explicit name of the parameter is the prefix, always.
            await Answer(backend, "POST", "/n/named", ("filter.min", "6"), ("year", "2025")),
            await Answer(backend, "POST", "/n/named", ("p.filter.min", "6"), ("p.year", "2025")),
            await Answer(backend, "POST", "/n/bound", ("p.filter.min", "6"), ("p.year", "2025")),
            await Answer(backend, "POST", "/n/binder", ("p.filter.min", "6"), ("p.year", "2025")),
        ];

        Assert.Equal(
            ["0 0", "0 0", "5 2024", "0 0", "3 2024", "3 2024", "a.txt 2024", "a.txt 2024", "0 0", "6 2025", "6 2025", "6 2025"],
            lines);
    }

    [Fact]
    public async Task An_Empty_Name_Or_A_Binder_Of_Its_Own_Leaves_A_Forms_DTO_Without_A_Prefix()
    {
        await using var backend = await InlineBackend.HostAsync(Backend);

        string[] lines =
        [
            // A scalar member named like the parameter: the key "name" switches to the prefix.
            await Answer(backend, "POST", "/n/scalar", ("name", "n"), ("x", "1")),
            await Answer(backend, "POST", "/n/scalar", ("name.name", "n"), ("name.x", "1")),
            // An explicit empty name: no prefix, and no fallback to the parameter's name.
            await Answer(backend, "POST", "/n/emptyname", ("name", "n"), ("x", "1")),
            await Answer(backend, "POST", "/n/emptyname", ("name.name", "n"), ("name.x", "1")),
            await Answer(backend, "POST", "/n/emptyprefix", ("name", "n"), ("x", "1")),
            await Answer(backend, "POST", "/n/emptyprefix", ("name.name", "n"), ("name.x", "1")),
            await Answer(backend, "GET", "/n/emptyname", ("Name", "n"), ("X", "1")),
            // A member that only starts with the parameter's name is no key under it.
            await Answer(backend, "POST", "/n/mode", ("filterMode", "m"), ("x", "1")),
            // A binder of its own reads the key it wants, here the parameter's name.
            await Answer(backend, "POST", "/n/boundtype", ("v", "3")),
            await Answer(backend, "POST", "/n/boundtype", ("v.v", "3")),
            await Answer(backend, "POST", "/n/provided", ("v", "3")),
            await Answer(backend, "POST", "/n/provided", ("v.v", "3")),
            // Without any binder the key "v" switches to the prefix, so v=3 binds nothing (SW2025).
            await Answer(backend, "POST", "/n/single", ("v", "3")),
            await Answer(backend, "POST", "/n/single", ("v.v", "3")),
        ];

        Assert.Equal(["null 0", "n 1", "n 1", "null 0", "n 1", "null 0", "n 1", "m 1", "3", "400", "3", "400", "0", "3"], lines);
    }

    [Fact]
    public async Task A_Member_Of_An_Object_In_A_Form_Is_Read_Under_Its_Explicit_Name_And_Files_And_Enums_As_Elsewhere()
    {
        await using var backend = await InlineBackend.HostAsync(Backend);

        string[] lines =
        [
            // [FromForm(Name)], [ModelBinder(Name)] and [BindProperty(Name)] name the key; the
            // property's name is no key then. [FromQuery] reads the query, not the form.
            await Answer(backend, "POST", "/n/names", ("inner.a", "1"), ("inner.b", "2"), ("inner.c", "3"), ("inner.d", "4")),
            await Answer(backend, "POST", "/n/names", ("inner.A1", "1"), ("inner.B1", "2"), ("inner.C1", "3")),
            // A file inside an object is a part under the member's key.
            await AnswerWithFiles(backend, "/n/docs", [("in.file", "a.txt"), ("in.files", "b.txt"), ("in.files", "c.txt")]),
            // An enum by name or by number; [Flags] also as "Read, Write"; [EnumMember] text not.
            await Answer(backend, "POST", "/n/levels", ("in.a", "Read, Write"), ("in.l", "High")),
            await Answer(backend, "POST", "/n/levels", ("in.a", "3"), ("in.l", "2")),
            await Answer(backend, "POST", "/n/levels", ("in.l", "lo")),
            // A type with a model binder of its own is read by that binder, from its own key.
            await Answer(backend, "POST", "/n/point", ("in", "7")),
            await Answer(backend, "POST", "/n/point", ("in.x", "7")),
        ];

        Assert.Equal(
            ["1 2 3 ", "   ", "a.txt [b.txt c.txt]", "Read, Write High", "Read, Write High", "400", "7", "null"],
            lines);
    }
}
