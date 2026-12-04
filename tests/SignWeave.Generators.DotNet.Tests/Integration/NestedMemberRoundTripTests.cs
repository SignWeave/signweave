using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #294: the members of an object inside a form or a query object. The client sends what model
/// binding reads, the way it reads it, and its types ask for nothing it does not send.
/// <list type="bullet">
///   <item>An object in a form is sent member by member, behind the field's name (<c>in.X=7</c>,
///   <c>in.Deep.Y=3</c>), with lists as repeated keys.</item>
///   <item>An object its initializer creates (<c>= new()</c>) is required where the server
///   demands a key inside it: the server refuses the request without one.</item>
///   <item>A member the client cannot send (a type that parses itself, an object that contains
///   itself) is not part of the record of an object that is only bound.</item>
/// </list>
/// What the framework does is pinned by <see cref="NestedMemberBindingTests"/>.
/// </summary>
public sealed class NestedMemberRoundTripTests
{
    private const string Backend = """
        using System.Diagnostics.CodeAnalysis;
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
        }

        // A record class that parses itself (#315): in a type that is only bound, in a JSON body
        // as well, in a response as well, and inside an object of a query and a form.
        public sealed record Span(int From, int To) : IParsable<Span>
        {
            public static Span Parse(string s, IFormatProvider? provider) => TryParse(s, provider, out var r) ? r : throw new FormatException();
            public static bool TryParse([NotNullWhen(true)] string? s, IFormatProvider? provider, [MaybeNullWhen(false)] out Span result)
            {
                result = null;
                if (s?.Split('-') is not [var from, var to] || !int.TryParse(from, out var f) || !int.TryParse(to, out var t))
                    return false;
                result = new Span(f, t);
                return true;
            }
            public override string ToString() => $"{From}~{To}";
        }
        public sealed class Both { public int Page { get; set; } public Span? S { get; set; } }
        public sealed class Echoed { public Span? S { get; set; } public string? Text { get; set; } }
        public sealed class SpanBox { public Span? S { get; set; } }
        public sealed class Spanned { public SpanBox In { get; set; } = new(); public Span? S { get; set; } public int Page { get; set; } }

        public sealed class Deep { public int Y { get; set; } }
        public sealed class Inner { public int X { get; set; } public List<int>? Items { get; set; } public Deep? Deep { get; set; } }
        public sealed class Node { public int V { get; set; } public Node? Next { get; set; } }
        public sealed class Req { public string Name { get; set; } public int Count { get; set; } }
        public sealed class Mid { public Req Leaf { get; set; } = new(); }

        public sealed class Upload
        {
            public Inner In { get; set; } = new();
            public Req Must { get; set; }
            public Mid M { get; set; } = new();
            public Node? Node { get; set; }
            public string? Note { get; set; }
            public override string ToString()
                => $"{In.X} [{string.Join(" ", In.Items ?? [])}] {In.Deep?.Y.ToString() ?? "null"} {Must.Name}/{Must.Count} {M.Leaf.Name} {Node?.V.ToString() ?? "null"} {Note ?? "null"}";
        }

        public sealed class Search
        {
            public Req Owner { get; set; } = new();
            public Rng Range { get; set; }
            public Node? Node { get; set; }
            public string? Text { get; set; }
            public override string ToString() => $"{Owner.Name}/{Owner.Count} {Range.Lo}..{Range.Hi} {Node?.V.ToString() ?? "null"} {Text ?? "null"}";
        }

        // Types that more than one operation uses: what one leaves out, another sends.
        public sealed class Customer { public string? Name { get; set; } public Order? LastOrder { get; set; } }
        public sealed class Order { public int Number { get; set; } public Customer? Buyer { get; set; } }
        public sealed class Page { [FromQuery] public int? Size { get; set; } public int Index { get; set; } }
        public sealed class Listing { public Page Paging { get; set; } = new(); public string? Text { get; set; } }
        public sealed class Sources { [FromQuery] public int? Q { get; set; } [FromForm(Name = "f")] public int? F { get; set; } public int X { get; set; } }
        public sealed class SourcesHolder { public Sources In { get; set; } = new(); public int Z { get; set; } }

        // Names, prefixes and the other ways model binding reads a form.
        [Flags] public enum Access { None = 0, Read = 1, Write = 2 }
        public sealed class Filter { public int Min { get; set; } }
        public sealed class Report { public Filter Filter { get; set; } = new(); public int Year { get; set; } }
        public sealed class Named { [FromForm(Name = "a")] public int? A1 { get; set; } [BindProperty(Name = "b")] public int? B1 { get; set; } public Access Rights { get; set; } }
        public sealed class Opt { public int? A { get; set; } }
        public sealed class Bare { [BindRequired] public Opt Must { get; set; } = new(); }
        public sealed class Labels
        {
            [FromForm(Name = "inner")] public Named In { get; set; } = new();
            public Req Got { get; } = new();
            public Req? Maybe { get; set; } = new();
            public string? Note { get; set; }
        }

        // An explicit empty name, a member that only starts with the parameter's name, and a
        // binder of its own, on the type or registered through a provider: no prefix.
        public sealed class NameDto { public string? Name { get; set; } public int X { get; set; } }
        public sealed class ModeDto { public string? FilterMode { get; set; } public int X { get; set; } }
        public interface IValue { int V { get; set; } }
        public sealed class ValueBinder<T> : IModelBinder where T : IValue, new()
        {
            public Task BindModelAsync(ModelBindingContext context)
            {
                if (context.ValueProvider.GetValue(context.ModelName).FirstValue is { } text && int.TryParse(text, out var v))
                    context.Result = ModelBindingResult.Success(new T { V = v });
                return Task.CompletedTask;
            }
        }
        [ModelBinder(typeof(ValueBinder<Bound>))] public sealed class Bound : IValue { public int V { get; set; } }
        public sealed class Provided : IValue { public int V { get; set; } }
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

        [ApiController, Route("api/nest")]
        public class NestController : ControllerBase
        {
            [HttpPost("upload")] public string[] Upload([FromForm] Upload upload) => [upload.ToString()];
            [HttpGet("find")] public string[] Find([FromQuery] Search search) => [search.ToString()];
            [HttpGet("customers")] public string[] Customers([FromQuery] Customer c) => [$"{c.Name} {c.LastOrder?.Number}"];
            [HttpGet("orders")] public string[] Orders([FromQuery] Order o) => [$"{o.Number} {o.Buyer?.Name}"];
            [HttpGet("listing")] public string[] FindListing([FromQuery] Listing l) => [$"{l.Text} {l.Paging.Index} {l.Paging.Size?.ToString() ?? "-"}"];
            [HttpPost("listing")] public string[] SaveListing([FromForm] Listing l) => [$"{l.Text} {l.Paging.Index} {l.Paging.Size?.ToString() ?? "-"}"];
            [HttpGet("sources")] public string[] FindSources([FromQuery] SourcesHolder s) => [$"{s.In.Q?.ToString() ?? "-"} {s.In.F?.ToString() ?? "-"} {s.In.X} {s.Z}"];
            [HttpPost("sources")] public string[] SaveSources([FromForm] SourcesHolder s) => [$"{s.In.Q?.ToString() ?? "-"} {s.In.F?.ToString() ?? "-"} {s.In.X} {s.Z}"];
            [HttpPost("report")] public string[] MakeReport([FromForm] Report filter) => [$"{filter.Filter.Min} {filter.Year}"];
            [HttpPost("named")] public string[] NamedReport([FromForm(Name = "p")] Report report) => [$"{report.Filter.Min} {report.Year}"];
            [HttpPost("bare")] public string[] SaveBare([FromForm] Bare bare) => [$"{bare.Must.A}"];
            [HttpPost("labels")] public string[] Label([FromForm] Labels labels)
                => [$"{labels.In.A1} {labels.In.B1} {labels.In.Rights} {labels.Got.Name} {labels.Maybe?.Name} {labels.Note}"];
            [HttpPost("scalar")] public string[] Scalar([FromForm] NameDto name) => [$"{name.Name ?? "-"} {name.X}"];
            [HttpPost("emptyname")] public string[] EmptyName([FromForm(Name = "")] NameDto name) => [$"{name.Name ?? "-"} {name.X}"];
            [HttpPost("emptyprefix")] public string[] EmptyPrefix([FromForm, Bind(Prefix = "")] NameDto name) => [$"{name.Name ?? "-"} {name.X}"];
            [HttpGet("emptyname")] public string[] FindEmptyName([FromQuery(Name = "")] NameDto name) => [$"{name.Name ?? "-"} {name.X}"];
            [HttpPost("mode")] public string[] Mode([FromForm] ModeDto filter) => [$"{filter.FilterMode ?? "-"} {filter.X}"];
            [HttpPost("bound")] public string[] SaveBound([FromForm] Bound v) => [$"{v.V}"];
            [HttpPost("provided")] public string[] SaveProvided([FromForm] Provided v) => [$"{v.V}"];
            [HttpGet("both")] public string[] FindBoth([FromQuery] Both b) => [$"{b.Page} {b.S?.ToString() ?? "null"}"];
            [HttpPost("both")] public string[] SaveBoth(Both b) => [$"{b.Page} {b.S?.ToString() ?? "null"}"];
            [HttpGet("echoed")] public Echoed Echo([FromQuery] Echoed e) => e;
            [HttpGet("spanned")] public string[] FindSpanned([FromQuery] Spanned sp) => [$"{sp.S?.ToString() ?? "null"} {sp.In.S?.ToString() ?? "null"} {sp.Page}"];
            [HttpPost("spanned")] public string[] SaveSpanned([FromForm] Spanned sp) => [$"{sp.S?.ToString() ?? "null"} {sp.In.S?.ToString() ?? "null"} {sp.Page}"];
        }
        """;

    private static readonly Lazy<InlineDotNetClient> Client = new(() => InlineDotNetClient.Generate(Backend));

    [Fact]
    public async Task An_Object_Is_Sent_Member_By_Member_And_Arrives()
    {
        await using var backend = await InlineBackend.HostAsync(Backend);
        var client = Client.Value;

        object Req(string name, int? count = null) => client.Create("Req", name, count);
        object Mid(string name) => client.Create("Mid", Req(name));
        var full = client.Create("NestUploadForm", Req("a", 2), Mid("b"),
            client.Create("Inner", 7, new List<int> { 1, 2 }, client.Create("Deep", 3)), client.Create("Node", 4), "n");
        var least = client.Create("NestUploadForm", Req("c"), Mid("d"), null, null, null);
        var search = client.Create("Search", Req("e", 5), client.Create("Node", 6), "t");
        // A type that parses itself is an init property of its text (#315).
        search.GetType().GetProperty("Range")!.SetValue(search, "1,2");

        var actual = string.Join("\n",
            await client.CallAsync(backend, "NestClient", "UploadAsync", full),
            await client.CallAsync(backend, "NestClient", "UploadAsync", least),
            await client.CallAsync(backend, "NestClient", "FindAsync", search));

        Assert.Equal(
            """
            POST /api/nest/upload {in.X=7&in.Items=1&in.Items=2&in.Deep.Y=3&must.Name=a&must.Count=2&m.Leaf.Name=b&m.Leaf.Count=0&node.V=4&note=n} → 7 [1 2] 3 a/2 b 4 n
            POST /api/nest/upload {must.Name=c&must.Count=0&m.Leaf.Name=d&m.Leaf.Count=0} → 0 [] null c/0 d null null
            GET /api/nest/find?Owner.Name=e&Owner.Count=5&Range=1%2C2&Node.V=6&Text=t → e/5 1..2 6 t
            """,
            actual);
    }

    [Fact]
    public async Task A_Type_That_Parses_Itself_Is_Sent_As_Its_Text_Where_The_Record_Can_Hold_It()
    {
        await using var backend = await InlineBackend.HostAsync(Backend);
        var client = Client.Value;

        object With(object record, string member, object value)
        {
            record.GetType().GetProperty(member)!.SetValue(record, value);
            return record;
        }
        object WithText(object record, string text) => With(record, "S", text);
        var spanned = WithText(With(client.Create("Spanned", 3), "In", WithText(client.Create("SpanBox"), "7-8")), "9-10");
        // The object is new to the form, so it comes after the fields earlier versions had.
        var form = client.Create("NestSaveSpannedForm", "13-14", null, WithText(client.Create("SpanBox"), "11-12"));

        var actual = string.Join("\n",
            await client.CallAsync(backend, "NestClient", "FindSpannedAsync", spanned),
            await client.CallAsync(backend, "NestClient", "SaveSpannedAsync", form),
            // One record for a JSON body and a query, or for a query and a response: the record
            // has the object, so the query has no text for it.
            await client.CallAsync(backend, "NestClient", "FindBothAsync", client.Create("Both", 1, client.Create("Span", 1, 2))),
            await client.CallAsync(backend, "NestClient", "SaveBothAsync", client.Create("Both", 2, client.Create("Span", 3, 4))),
            // Only the request counts here.
            (await client.CallAsync(backend, "NestClient", "EchoAsync", client.Create("Echoed", null, "t"))).Split(" → ")[0]);

        Assert.Equal(
            """
            GET /api/nest/spanned?In.S=7-8&S=9-10&Page=3 → 9~10 7~8 3
            POST /api/nest/spanned {s=13-14&in.S=11-12} → 13~14 11~12 0
            GET /api/nest/both?Page=1 → 1 null
            POST /api/nest/both → 2 3~4
            GET /api/nest/echoed?Text=t
            """,
            actual);
    }

    [Fact]
    public void A_Type_That_Parses_Itself_Is_An_Init_Property_Of_Its_Text_Or_Left_Out_With_A_Warning()
    {
        var client = Client.Value;

        // Only bound: an init property, so a call by position stays what it was. An object that
        // only such members fill is an init property too (In).
        Assert.Contains("public sealed record SpanBox\n{\n    [global::System.Text.Json.Serialization.JsonIgnore(Condition = global::System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public string? S { get; init; }\n}",
            client.Files.Single(f => f.RelativePath == "Contracts.cs").Contents, StringComparison.Ordinal);
        Assert.Equal(["Page"], client.Type("Spanned").GetConstructors().Single().GetParameters().Select(p => p.Name));
        // A JSON body or a response has the object: the record keeps it, and the query leaves it out.
        Assert.Equal(["Page", "S"], client.Type("Both").GetConstructors().Single().GetParameters().Select(p => p.Name));
        Assert.Equal(
            [
                "SW2007 Nest.Echo: 'e.S' is or holds a type the backend parses from one text, which model binding reads. The dotnet client has one record for its type, which a response has as an object, so it cannot hold that text, and the member is left out of the request. The typescript, vue and react clients send that text.",
                "SW2007 Nest.FindBoth: 'b.S' is or holds a type the backend parses from one text, which model binding reads. The dotnet client has one record for its type, which a JSON payload has as an object, so it cannot hold that text, and the member is left out of the request. The typescript, vue and react clients send that text.",
            ],
            client.Diagnostics.Where(d => d.Message.Contains("parses from one text", StringComparison.Ordinal)).Select(d => $"{d.Code} {d.Subject}: {d.Message}").Order(StringComparer.Ordinal));
    }

    [Fact]
    public void The_Records_Ask_For_What_The_Server_Demands_And_Nothing_The_Client_Does_Not_Send()
    {
        var client = Client.Value;

        // An object of a form is a field of its record's type. One its initializer creates is
        // required where the server demands a key inside it (M), and optional otherwise (In).
        Assert.Contains("public sealed record NestUploadForm(Req Must, Mid M, Inner? In = null, Node? Node = null, string? Note = null);",
            client.RestClients, StringComparison.Ordinal);
        // The same in a query object; a type that parses itself and an object that contains
        // itself are not sent, so the records do not have them.
        Assert.Equal(["Owner", "Node", "Text"], client.Type("Search").GetConstructors().Single().GetParameters().Select(p => p.Name));
        Assert.Equal(["V"], client.Type("Node").GetConstructors().Single().GetParameters().Select(p => p.Name));
        Assert.Contains(client.Diagnostics, d => d.Code == "SW2005" && d.Message.StartsWith("'Node.Next' is an object that contains itself", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_Member_One_Operation_Leaves_Out_And_Another_Sends_Stays_And_Arrives()
    {
        await using var backend = await InlineBackend.HostAsync(Backend);
        var client = Client.Value;

        // Customer and Order contain each other: each query leaves out the other's way back,
        // which the other query sends. A member that names its source is sent from there only.
        var customer = client.Create("Customer", "x", client.Create("Order", 7, null));
        var order = client.Create("Order", 8, client.Create("Customer", "y", null));
        var listing = client.Create("Listing", client.Create("Page", 5, 2), "t");
        var sources = client.Create("SourcesHolder", client.Create("Sources", 1, 2, 3), 4);

        var actual = string.Join("\n",
            await client.CallAsync(backend, "NestClient", "CustomersAsync", customer),
            await client.CallAsync(backend, "NestClient", "OrdersAsync", order),
            await client.CallAsync(backend, "NestClient", "FindListingAsync", listing),
            await client.CallAsync(backend, "NestClient", "SaveListingAsync", client.Create("NestSaveListingForm", client.Create("Page", 5, 2), "t")),
            await client.CallAsync(backend, "NestClient", "FindSourcesAsync", sources),
            await client.CallAsync(backend, "NestClient", "SaveSourcesAsync", client.Create("NestSaveSourcesForm", client.Create("Sources", 1, 2, 3), 4)));

        Assert.Equal(
            """
            GET /api/nest/customers?Name=x&LastOrder.Number=7 → x 7
            GET /api/nest/orders?Number=8&Buyer.Name=y → 8 y
            GET /api/nest/listing?Paging.Size=5&Paging.Index=2&Text=t → t 2 5
            POST /api/nest/listing {paging.Index=2&text=t} → t 2 -
            GET /api/nest/sources?In.Q=1&In.X=3&Z=4 → 1 - 3 4
            POST /api/nest/sources {in.f=2&in.X=3&z=4} → - 2 3 4
            """,
            actual);
    }

    [Fact]
    public void A_Record_Keeps_Every_Member_Some_Operation_Sends()
    {
        var client = Client.Value;

        string[] Members(string type) => client.Type(type).GetConstructors().Single().GetParameters().Select(p => p.Name!).ToArray();
        Assert.Equal(["Name", "LastOrder"], Members("Customer"));
        Assert.Equal(["Number", "Buyer"], Members("Order"));
        Assert.Equal(["Size", "Index"], Members("Page"));
        Assert.Equal(["Q", "F", "X"], Members("Sources"));
        // An object that an auto-property holds without a setter is sent, and it is required:
        // the server refuses the form without a key inside it. Maybe admits null, so its member
        // has null as default, like any required member that admits null.
        Assert.Contains("public sealed record NestLabelForm(Req Got, Named? Inner = null, Req? Maybe = null, string? Note = null);",
            client.RestClients, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_Form_Is_Sent_Under_The_Names_And_The_Prefix_The_Server_Reads()
    {
        await using var backend = await InlineBackend.HostAsync(Backend);
        var client = Client.Value;

        object Req(string name) => client.Create("Req", name, null);
        var actual = string.Join("\n",
            await client.CallAsync(backend, "NestClient", "MakeReportAsync", client.Create("NestMakeReportForm", client.Create("Filter", 5), 2024)),
            await client.CallAsync(backend, "NestClient", "NamedReportAsync", client.Create("NestNamedReportForm", client.Create("Filter", 6), 2025)),
            await client.CallAsync(backend, "NestClient", "LabelAsync",
                client.Create("NestLabelForm", Req("g"), client.Create("Named", 1, 2, Enum.ToObject(client.Type("Access"), 3)), Req("m"), "n")));

        // A key of the form is under the parameter's name (filter.min), so model binding reads
        // every member behind that name: the client puts them all there. An explicit name of the
        // parameter is always the prefix. A member's explicit name is its key; an enum in a form
        // goes by number, as for the form's own fields.
        Assert.Equal(
            """
            POST /api/nest/report {filter.filter.Min=5&filter.year=2024} → 5 2024
            POST /api/nest/named {p.filter.Min=6&p.year=2025} → 6 2025
            POST /api/nest/labels {inner.a=1&inner.b=2&inner.Rights=3&got.Name=g&got.Count=0&maybe.Name=m&maybe.Count=0&note=n} → 1 2 Read, Write g m n
            """,
            actual);
    }

    [Fact]
    public async Task An_Empty_Name_Or_A_Binder_Of_Its_Own_Keeps_A_Form_Without_The_Prefix()
    {
        await using var backend = await InlineBackend.HostAsync(Backend);
        var client = Client.Value;

        var actual = string.Join("\n",
            await client.CallAsync(backend, "NestClient", "ScalarAsync", client.Create("NestScalarForm", "n", 1)),
            await client.CallAsync(backend, "NestClient", "EmptyNameAsync", client.Create("NestEmptyNameForm", "n", 1)),
            await client.CallAsync(backend, "NestClient", "EmptyPrefixAsync", client.Create("NestEmptyPrefixForm", "n", 1)),
            await client.CallAsync(backend, "NestClient", "FindEmptyNameAsync", client.Create("NameDto", "n", 1)),
            await client.CallAsync(backend, "NestClient", "ModeAsync", client.Create("NestModeForm", "m", 1)),
            await client.CallAsync(backend, "NestClient", "SaveBoundAsync", client.Create("NestSaveBoundForm", 3)),
            await client.CallAsync(backend, "NestClient", "SaveProvidedAsync", client.Create("NestSaveProvidedForm", 3)));

        // A key equal to the parameter's name switches model binding to the prefix, so the
        // client sends it (name.name). An explicit empty name means no prefix; a member that only
        // starts with the name is no key under it; a binder of its own reads its own keys.
        Assert.Equal(
            """
            POST /api/nest/scalar {name.name=n&name.x=1} → n 1
            POST /api/nest/emptyname {name=n&x=1} → n 1
            POST /api/nest/emptyprefix {name=n&x=1} → n 1
            GET /api/nest/emptyname?Name=n&X=1 → n 1
            POST /api/nest/mode {filterMode=m&x=1} → m 1
            POST /api/nest/bound {v=3} → 3
            POST /api/nest/provided {v=3} → 3
            """,
            actual);
    }

    [Fact]
    public async Task A_Form_Whose_Object_Adds_No_Part_Is_Sent_Empty()
    {
        await using var backend = await InlineBackend.HostAsync(Backend);
        var client = InlineDotNetClient.Generate(Backend, validationArm: true);

        // The object is required, but its members are all null, so it adds no part. The form is
        // sent empty, as urlencoded: the server reads it and says which key it misses. A
        // multipart form without a part it cannot read at all.
        var (sent, result) = await client.ResultAsync(backend, "NestClient", "SaveBareAsync", client.Create("NestSaveBareForm", client.Create("Opt", [null])));
        var problem = result!.GetType().GetProperty("Value")!.GetValue(result)!;
        var errors = (IDictionary<string, string[]>)problem.GetType().GetProperty("Errors")!.GetValue(problem)!;
        var actual = sent + " → " + string.Join(", ", errors.Keys);

        Assert.Equal("POST /api/nest/bare → Must", actual);
    }
}
