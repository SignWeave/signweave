using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #294: the members of an object inside a form or a query object. The client sends what model
/// binding reads, the way it reads it, and its type asks for nothing it does not send.
/// <list type="bullet">
///   <item>An object in a form is sent member by member, behind the field's name (<c>in.X=7</c>,
///   <c>in.Deep.Y=3</c>), with lists as repeated keys.</item>
///   <item>An object its initializer creates (<c>= new()</c>) is required where the server
///   demands a key inside it: the server refuses the request without one.</item>
///   <item>A member the client cannot send (a type that parses itself, an object that contains
///   itself) is not part of the type of an object that is only bound.</item>
/// </list>
/// What the framework does is pinned by <c>NestedMemberBindingTests</c> in the .NET generator's tests.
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
        public sealed class Filter { public int Min { get; set; } }
        public sealed class Report { public Filter Filter { get; set; } = new(); public int Year { get; set; } }
        public sealed class Named { [FromForm(Name = "a")] public int? A1 { get; set; } [BindProperty(Name = "b")] public int? B1 { get; set; } }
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
            [HttpPost("labels")] public string[] Label([FromForm] Labels labels)
                => [$"{labels.In.A1} {labels.In.B1} {labels.Got.Name} {labels.Maybe?.Name} {labels.Note}"];
            [HttpPost("scalar")] public string[] Scalar([FromForm] NameDto name) => [$"{name.Name ?? "-"} {name.X}"];
            [HttpPost("emptyname")] public string[] EmptyName([FromForm(Name = "")] NameDto name) => [$"{name.Name ?? "-"} {name.X}"];
            [HttpPost("emptyprefix")] public string[] EmptyPrefix([FromForm, Bind(Prefix = "")] NameDto name) => [$"{name.Name ?? "-"} {name.X}"];
            [HttpGet("emptyname")] public string[] FindEmptyName([FromQuery(Name = "")] NameDto name) => [$"{name.Name ?? "-"} {name.X}"];
            [HttpPost("mode")] public string[] Mode([FromForm] ModeDto filter) => [$"{filter.FilterMode ?? "-"} {filter.X}"];
            [HttpPost("bound")] public string[] SaveBound([FromForm] Bound v) => [$"{v.V}"];
            [HttpPost("provided")] public string[] SaveProvided([FromForm] Provided v) => [$"{v.V}"];
        }
        """;

    private static readonly Lazy<IReadOnlyList<EmittedFile>> Files = new(() => RecordedRequests.Generate(InlineBackend.Compile(Backend)));

    private static string File(string path) => Files.Value.First(f => f.RelativePath == path).Contents;

    private const string Script = """
        import { createNestClient } from "./rest-client";
        import { adapter } from "./recorder";
        import { ok } from "./runtime/http-adapter";

        async function main(): Promise<void> {
            const nest = createNestClient(adapter);
            // The form's keys are camel-cased; the records keep the backend's wire names.
            console.log("RESULT " + JSON.stringify(await ok(nest.upload({
                in: { X: 7, Items: [1, 2], Deep: { Y: 3 } },
                must: { Name: "a", Count: 2 },
                m: { Leaf: { Name: "b" } },
                node: { V: 4 },
                note: "n",
            }))));
            console.log("RESULT " + JSON.stringify(await ok(nest.upload({ must: { Name: "c" }, m: { Leaf: { Name: "d" } } }))));
            const search = { Owner: { Name: "e", Count: 5 }, Node: { V: 6 }, Text: "t" };
            console.log("RESULT " + JSON.stringify([nest.find.url(search), await ok(nest.find(search))]));
        }

        // What one operation leaves out and another sends stays in the type.
        async function shared(): Promise<void> {
            const nest = createNestClient(adapter);
            const customer = { Name: "x", LastOrder: { Number: 7 } };
            console.log("RESULT " + JSON.stringify([nest.customers.url(customer), await ok(nest.customers(customer))]));
            const order = { Number: 8, Buyer: { Name: "y" } };
            console.log("RESULT " + JSON.stringify([nest.orders.url(order), await ok(nest.orders(order))]));
            const listing = { Paging: { Size: 5, Index: 2 }, Text: "t" };
            console.log("RESULT " + JSON.stringify([nest.findListing.url(listing), await ok(nest.findListing(listing))]));
            console.log("RESULT " + JSON.stringify(await ok(nest.saveListing({ paging: listing.Paging, text: "t" }))));
            const sources = { In: { Q: 1, F: 2, X: 3 }, Z: 4 };
            console.log("RESULT " + JSON.stringify([nest.findSources.url(sources), await ok(nest.findSources(sources))]));
            console.log("RESULT " + JSON.stringify(await ok(nest.saveSources({ in: sources.In, z: 4 }))));
        }

        // The names and the prefix the server reads a form under.
        async function names(): Promise<void> {
            const nest = createNestClient(adapter);
            console.log("RESULT " + JSON.stringify(await ok(nest.makeReport({ filter: { Min: 5 }, year: 2024 }))));
            console.log("RESULT " + JSON.stringify(await ok(nest.namedReport({ filter: { Min: 6 }, year: 2025 }))));
            console.log("RESULT " + JSON.stringify(await ok(nest.label({ inner: { A1: 1, B1: 2 }, got: { Name: "g" }, maybe: { Name: "m" }, note: "n" }))));
        }

        // Where the server reads a form without the prefix.
        async function prefixes(): Promise<void> {
            const nest = createNestClient(adapter);
            console.log("RESULT " + JSON.stringify(await ok(nest.scalar({ name: "n", x: 1 }))));
            console.log("RESULT " + JSON.stringify(await ok(nest.emptyName({ name: "n", x: 1 }))));
            console.log("RESULT " + JSON.stringify(await ok(nest.emptyPrefix({ name: "n", x: 1 }))));
            const query = { Name: "n", X: 1 };
            console.log("RESULT " + JSON.stringify([nest.findEmptyName.url(query), await ok(nest.findEmptyName(query))]));
            console.log("RESULT " + JSON.stringify(await ok(nest.mode({ filterMode: "m", x: 1 }))));
            console.log("RESULT " + JSON.stringify(await ok(nest.saveBound({ v: 3 }))));
            console.log("RESULT " + JSON.stringify(await ok(nest.saveProvided({ v: 3 }))));
        }
        """;

    /// <summary>The script that runs one of its functions; the others are only named, which a strict compiler wants.</summary>
    private static string Run(string function) => Script + "\nvoid [main, shared, names, prefixes];\nvoid " + function + "();\n";

    [TypeScriptFact]
    public async Task An_Object_Is_Sent_Member_By_Member_And_Arrives()
    {
        await using var backend = await InlineBackend.HostAsync(Backend);

        var results = await ReplayedResponses.RoundTripAsync(Files.Value, Run("main"), backend.Http);

        var actual = string.Join("\n", results.Select(r => r.GetRawText()));
        Assert.True(actual == """
            ["7 [1 2] 3 a/2 b 4 n"]
            ["0 [] null c/0 d null null"]
            ["/api/nest/find?Owner.Name=e&Owner.Count=5&Node.V=6&Text=t",["e/5 0..0 6 t"]]
            """, actual);
    }

    [Fact]
    public void The_Types_Ask_For_What_The_Server_Demands_And_Nothing_The_Client_Does_Not_Send()
    {
        var rest = File("rest-client.ts");
        var schema = File("schema.ts");

        // An object of a form is a field of its record's type. One its initializer creates is
        // required where the server demands a key inside it (M), and optional otherwise (In).
        Assert.Contains("async upload(form: { in?: Inner | undefined; must: Req; m: Mid; node?: Node | null | undefined; note?: string | null | undefined }",
            rest, StringComparison.Ordinal);
        // The same in a query object; a type that parses itself and an object that contains
        // itself are not sent, so the type does not have them.
        Assert.Contains("export interface Search {\n    Owner: Req;\n    Node?: Node | null | undefined;\n    Text?: string | null | undefined;\n}", schema, StringComparison.Ordinal);
        Assert.Contains("export interface Node {\n    V?: number | undefined;\n}", schema, StringComparison.Ordinal);
    }

    [TypeScriptFact]
    public async Task A_Member_One_Operation_Leaves_Out_And_Another_Sends_Stays_And_Arrives()
    {
        await using var backend = await InlineBackend.HostAsync(Backend);

        var results = await ReplayedResponses.RoundTripAsync(Files.Value, Run("shared"), backend.Http);

        // Customer and Order contain each other: each query leaves out the other's way back,
        // which the other query sends. A member that names its source is sent from there only.
        var actual = string.Join("\n", results.Select(r => r.GetRawText()));
        Assert.True(actual == """
            ["/api/nest/customers?Name=x&LastOrder.Number=7",["x 7"]]
            ["/api/nest/orders?Number=8&Buyer.Name=y",["8 y"]]
            ["/api/nest/listing?Paging.Size=5&Paging.Index=2&Text=t",["t 2 5"]]
            ["t 2 -"]
            ["/api/nest/sources?In.Q=1&In.X=3&Z=4",["1 - 3 4"]]
            ["- 2 3 4"]
            """, actual);
    }

    [TypeScriptFact]
    public async Task A_Form_Is_Sent_Under_The_Names_And_The_Prefix_The_Server_Reads()
    {
        await using var backend = await InlineBackend.HostAsync(Backend);

        var results = await ReplayedResponses.RoundTripAsync(Files.Value, Run("names"), backend.Http);

        // A key of the form is under the parameter's name (filter.min), so model binding reads
        // every member behind that name: the client puts them all there. An explicit name of the
        // parameter is always the prefix, and a member's explicit name is its key.
        var actual = string.Join("\n", results.Select(r => r.GetRawText()));
        Assert.True(actual == """
            ["5 2024"]
            ["6 2025"]
            ["1 2 g m n"]
            """, actual);
        var rest = File("rest-client.ts");
        Assert.Contains("__form.append(\"filter.filter.Min\", String(__value));", rest, StringComparison.Ordinal);
        Assert.Contains("__form.append(\"p.year\", String(form.year));", rest, StringComparison.Ordinal);
        Assert.Contains("__form.append(\"inner.a\", String(__value));", rest, StringComparison.Ordinal);
    }

    [TypeScriptFact]
    public async Task An_Empty_Name_Or_A_Binder_Of_Its_Own_Keeps_A_Form_Without_The_Prefix()
    {
        await using var backend = await InlineBackend.HostAsync(Backend);

        var results = await ReplayedResponses.RoundTripAsync(Files.Value, Run("prefixes"), backend.Http);

        // A key equal to the parameter's name switches model binding to the prefix, so the
        // client sends it. An explicit empty name means no prefix; a member that only starts with
        // the name is no key under it; a binder of its own reads its own keys.
        var actual = string.Join("\n", results.Select(r => r.GetRawText()));
        Assert.True(actual == """
            ["n 1"]
            ["n 1"]
            ["n 1"]
            ["/api/nest/emptyname?Name=n&X=1",["n 1"]]
            ["m 1"]
            ["3"]
            ["3"]
            """, actual);
        var rest = File("rest-client.ts");
        Assert.Contains("__form.append(\"name.name\", String(form.name));", rest, StringComparison.Ordinal);
        Assert.Contains("__form.append(\"filterMode\", String(form.filterMode));", rest, StringComparison.Ordinal);
    }

    [Fact]
    public void A_Type_Keeps_Every_Member_Some_Operation_Sends()
    {
        var rest = File("rest-client.ts");
        var schema = File("schema.ts");

        Assert.Contains("export interface Customer {\n    Name?: string | null | undefined;\n    LastOrder?: Order | null | undefined;\n}", schema, StringComparison.Ordinal);
        Assert.Contains("export interface Order {\n    Number?: number | undefined;\n    Buyer?: Customer | null | undefined;\n}", schema, StringComparison.Ordinal);
        Assert.Contains("export interface Page {\n    Size?: number | null | undefined;\n    Index?: number | undefined;\n}", schema, StringComparison.Ordinal);
        Assert.Contains("export interface Sources {\n    Q?: number | null | undefined;\n    F?: number | null | undefined;\n    X?: number | undefined;\n}", schema, StringComparison.Ordinal);
        // An object that an auto-property holds without a setter is sent; it and an object that
        // admits null but is created by its initializer are required: the server refuses the
        // form without a key inside either.
        Assert.Contains("async label(form: { inner?: Named | undefined; got: Req; maybe: Req | null; note?: string | null | undefined }",
            rest, StringComparison.Ordinal);
    }

    [TypeScriptFact]
    public void The_Client_Type_Checks()
    {
        TypeScriptCheck.AssertTypeChecks(Files.Value.Select(f => (f.RelativePath, f.Contents)));
    }
}
