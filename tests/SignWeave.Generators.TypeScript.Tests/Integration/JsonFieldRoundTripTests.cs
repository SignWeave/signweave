using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #293, ADR 0042, for the TypeScript family: the fields the serializer writes and reads are
/// members of the type. A <c>readonly</c> field is written and not read, so only the response
/// shape has it. What the serializer does is pinned by the test of the same name in the .NET
/// generator's tests.
/// </summary>
public sealed class JsonFieldRoundTripTests
{
    private const string Backend = """
        using System.Text.Json.Serialization;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.Extensions.DependencyInjection;

        namespace Backend;

        public static class Startup
        {
            public static void Configure(IServiceCollection services)
                => services.AddControllers().AddJsonOptions(o => o.JsonSerializerOptions.IncludeFields = true);
        }

        public sealed class Point
        {
            public int X;
            [JsonInclude] private int _secret = 7;
            public readonly int Fixed = 3;
            [JsonInclude] internal string Note = "n";
            [JsonIgnore] public int Hidden;
            [JsonInclude] private string Code { get; set; } = "c";

            public Point Set(int secret, string code)
            {
                _secret = secret;
                Code = code;
                return this;
            }

            public override string ToString() => $"{X} {_secret} {Fixed} {Note} {Hidden} {Code}";
        }

        [ApiController, Route("api/points")]
        public class PointsController : ControllerBase
        {
            [HttpGet] public Point Get() => new Point { X = 1, Note = "m", Hidden = 5 }.Set(9, "d");

            [HttpPost] public string[] Echo(Point point) => [point.ToString()];
        }
        """;

    private static readonly Lazy<IReadOnlyList<EmittedFile>> Files = new(() => RecordedRequests.Generate(InlineBackend.Compile(Backend)));

    [Fact]
    public void The_Fields_Are_Members_And_A_Readonly_Field_Is_Only_Received()
    {
        var schema = Files.Value.Single(f => f.RelativePath == "schema.ts").Contents;

        Assert.Contains("export interface Point {\n    x: number;\n    _secret: number;\n    fixed: number;\n    note: string;\n    code: string;\n}\n", schema, StringComparison.Ordinal);
        Assert.Contains("export interface PointInput {\n    x: number;\n    _secret?: number;\n    note?: string;\n    code?: string;\n}\n", schema, StringComparison.Ordinal);
    }

    private const string Script = """
        import { createPointsClient } from "./rest-client";
        import { adapter } from "./recorder";
        import { ok } from "./runtime/http-adapter";

        async function main(): Promise<void> {
            const points = createPointsClient(adapter);
            console.log("RESULT " + JSON.stringify(await ok(points.get())));
            console.log("RESULT " + JSON.stringify(await ok(points.echo({ x: 2, _secret: 8, note: "o", code: "e" }))));
        }

        void main();
        """;

    [TypeScriptFact]
    public async Task The_Client_Reads_And_Sends_What_The_Backend_Writes_And_Reads()
    {
        await using var backend = await InlineBackend.HostAsync(Backend);

        var results = await ReplayedResponses.RoundTripAsync(Files.Value, Script, backend.Http);

        Assert.Equal(
            [
                """{"code":"d","x":1,"_secret":9,"fixed":3,"note":"m"}""",
                """["2 8 3 o 0 e"]""",
            ],
            results.Select(r => r.GetRawText()));
    }

    // A query and a form are bound by model binding, which sets public properties only: the
    // fields of a record that is only bound are not part of the request (#293).
    private const string BoundBackend = """
        using System.Text.Json.Serialization;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.Extensions.DependencyInjection;

        namespace Backend;

        public static class Startup
        {
            public static void Configure(IServiceCollection services)
                => services.AddControllers().AddJsonOptions(o => o.JsonSerializerOptions.IncludeFields = true);
        }

        public sealed class Filter
        {
            public int PublicField;
            [JsonInclude] private int _secret;
            [JsonInclude] internal int Hidden { get; set; }
            public int Page { get; set; }

            public override string ToString() => $"{PublicField} {_secret} {Hidden} {Page}";
        }

        [ApiController, Route("api/filters")]
        public class FiltersController : ControllerBase
        {
            [HttpGet] public string[] Query([FromQuery] Filter filter) => [filter.ToString()];

            [HttpPost] public string[] Form([FromForm] Filter filter) => [filter.ToString()];
        }
        """;

    private const string BoundScript = """
        import { createFiltersClient } from "./rest-client";
        import { adapter } from "./recorder";
        import { ok } from "./runtime/http-adapter";

        async function main(): Promise<void> {
            const filters = createFiltersClient(adapter);
            console.log("RESULT " + JSON.stringify(await ok(filters.query({ page: 2 }))));
            console.log("RESULT " + JSON.stringify(await ok(filters.form({ page: 3 }))));
        }

        void main();
        """;

    [TypeScriptFact]
    public async Task A_Query_And_A_Form_Have_No_Fields()
    {
        await using var backend = await InlineBackend.HostAsync(BoundBackend);
        var files = RecordedRequests.Generate(InlineBackend.Compile(BoundBackend));

        Assert.Contains("export interface Filter {\n    page?: number | undefined;\n}\n", files.Single(f => f.RelativePath == "schema.ts").Contents, StringComparison.Ordinal);

        var results = await ReplayedResponses.RoundTripAsync(files, BoundScript, backend.Http);

        Assert.Equal(["""["0 0 0 2"]""", """["0 0 0 3"]"""], results.Select(r => r.GetRawText()));
    }

    // A record that is a query, a form and a JSON body: the body has the fields, the query and
    // the form only what model binding sets (#293).
    private const string SharedBackend = """
        using System.Text.Json.Serialization;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.Extensions.DependencyInjection;

        namespace Backend;

        public static class Startup
        {
            public static void Configure(IServiceCollection services)
                => services.AddControllers().AddJsonOptions(o => o.JsonSerializerOptions.IncludeFields = true);
        }

        public sealed class Both
        {
            public int Page { get; set; }
            public int PublicField;
            [JsonInclude] private int Hidden { get; set; }

            public override string ToString() => $"{Page} {PublicField} {Hidden}";
        }

        // An object in a form, sent member by member (#294).
        public sealed class Wrapper
        {
            public Both Inner { get; set; } = new();
            public string Note { get; set; } = "";
        }

        [ApiController, Route("api/both")]
        public class BothController : ControllerBase
        {
            [HttpGet] public string[] Query([FromQuery] Both both) => [both.ToString()];

            [HttpPost("form")] public string[] Form([FromForm] Both both) => [both.ToString()];

            [HttpPost("wrapped")] public string[] Wrapped([FromForm] Wrapper wrapper) => [wrapper.Inner + " " + wrapper.Note];

            [HttpPost] public string[] Body(Both both) => [both.ToString()];
        }
        """;

    private const string SharedScript = """
        import { createBothClient } from "./rest-client";
        import { adapter } from "./recorder";
        import { ok } from "./runtime/http-adapter";

        async function main(): Promise<void> {
            const both = createBothClient(adapter);
            console.log("RESULT " + JSON.stringify(await ok(both.query({ page: 2 }))));
            console.log("RESULT " + JSON.stringify(await ok(both.form({ page: 3 }))));
            console.log("RESULT " + JSON.stringify(await ok(both.wrapped({ inner: { page: 7 }, note: "n" }))));
            console.log("RESULT " + JSON.stringify(await ok(both.body({ page: 4, publicField: 5, hidden: 6 }))));
            // Never called; only type-checked.
            // @ts-expect-error A query never sends a field.
            void (() => both.query({ page: 1, publicField: 1 }));
            // @ts-expect-error A form never sends a non-public property.
            void (() => both.form({ page: 1, hidden: 1 }));
            // @ts-expect-error Nor does an object in a form.
            void (() => both.wrapped({ inner: { page: 1, publicField: 1 } }));
            // @ts-expect-error The body has the field.
            void (() => both.body({ page: 1 }));
        }

        void main();
        """;

    [TypeScriptFact]
    public async Task A_Record_That_Is_Also_A_Body_Has_No_Fields_In_A_Query_Or_A_Form()
    {
        await using var backend = await InlineBackend.HostAsync(SharedBackend);
        var files = RecordedRequests.Generate(InlineBackend.Compile(SharedBackend));
        var client = files.Single(f => f.RelativePath == "rest-client.ts").Contents;

        Assert.Contains("query(both: Omit<Both, \"publicField\" | \"hidden\">, options?: RequestOptions)", client, StringComparison.Ordinal);
        // A form of the record's members has a type of its own, of what model binding sets.
        Assert.Contains("form(form: { page: number }, options?: RequestOptions)", client, StringComparison.Ordinal);
        // An object in a form has only what model binding sets as well.
        Assert.Contains("wrapped(form: { inner?: Omit<Both, \"publicField\" | \"hidden\"> | undefined; note?: string | undefined }", client, StringComparison.Ordinal);

        var results = await ReplayedResponses.RoundTripAsync(files, SharedScript, backend.Http);

        Assert.Equal(["""["2 0 0"]""", """["3 0 0"]""", """["7 0 0 n"]""", """["4 5 6"]"""], results.Select(r => r.GetRawText()));
    }

    // Objects inside a query object or a form, whose record is a JSON body as well (#293): at
    // every depth the parameter has only what model binding sets. A base's field is left out too.
    private const string NestedBackend = """
        using System.Text.Json.Serialization;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.Extensions.DependencyInjection;

        namespace Backend;

        public static class Startup
        {
            public static void Configure(IServiceCollection services)
                => services.AddControllers().AddJsonOptions(o => o.JsonSerializerOptions.IncludeFields = true);
        }

        public sealed class Inner
        {
            public int A { get; set; }
            public int F;
        }

        public sealed class Outer
        {
            public Inner In { get; set; } = new();
            public int Top { get; set; }
        }

        public sealed class Holder
        {
            public Outer Out { get; set; } = new();
        }

        public class BaseQuery
        {
            public int Page { get; set; }
            public int BaseField;
        }

        public sealed class DerivedQuery : BaseQuery
        {
            public int Extra { get; set; }
        }

        [ApiController, Route("api/n")]
        public class NController : ControllerBase
        {
            [HttpGet("outer")] public string[] Query([FromQuery] Outer outer) => [$"{outer.Top} {outer.In.A} {outer.In.F}"];

            [HttpPost("holder")] public string[] Form([FromForm] Holder holder) => [$"{holder.Out.Top} {holder.Out.In.A} {holder.Out.In.F}"];

            [HttpPost("inner")] public string[] Body(Inner inner) => [$"{inner.A} {inner.F}"];

            [HttpGet("derived")] public string[] Derived([FromQuery] DerivedQuery query) => [$"{query.Page} {query.BaseField} {query.Extra}"];

            [HttpPost("derived")] public string[] DerivedBody(DerivedQuery query) => [$"{query.Page} {query.BaseField} {query.Extra}"];
        }
        """;

    private const string NestedScript = """
        import { createNClient } from "./rest-client";
        import { adapter } from "./recorder";
        import { ok } from "./runtime/http-adapter";

        async function main(): Promise<void> {
            const n = createNClient(adapter);
            // The calls as they compiled before the fields were on the wire.
            console.log("RESULT " + JSON.stringify(await ok(n.query({ in: { a: 1 }, top: 2 }))));
            console.log("RESULT " + JSON.stringify(await ok(n.form({ out: { in: { a: 3 }, top: 4 } }))));
            console.log("RESULT " + JSON.stringify(await ok(n.body({ a: 5, f: 6 }))));
            console.log("RESULT " + JSON.stringify(await ok(n.derived({ page: 7, extra: 8 }))));
            console.log("RESULT " + JSON.stringify(n.query.url({ in: { a: 1 }, top: 2 })));
            // Never called; only type-checked.
            // @ts-expect-error An object in a query object never sends a field.
            void (() => n.query({ in: { a: 1, f: 1 }, top: 2 }));
            // @ts-expect-error Nor does an object two levels down in a form.
            void (() => n.form({ out: { in: { a: 1, f: 1 }, top: 2 } }));
            // @ts-expect-error Nor does the base of a query object.
            void (() => n.derived({ page: 1, extra: 1, baseField: 1 }));
            // @ts-expect-error The body has the field.
            void (() => n.body({ a: 1 }));
        }

        void main();
        """;

    [TypeScriptFact]
    public async Task An_Object_Inside_A_Query_Or_A_Form_Has_No_Fields_At_Any_Depth()
    {
        await using var backend = await InlineBackend.HostAsync(NestedBackend);
        var files = RecordedRequests.Generate(InlineBackend.Compile(NestedBackend));
        var client = files.Single(f => f.RelativePath == "rest-client.ts").Contents;

        Assert.Contains(
            "query(outer: { [K0 in keyof Outer]: K0 extends \"in\" ? (Outer[K0] extends infer V0 ? V0 extends object ? Omit<V0, \"f\"> : V0 : never) : Outer[K0] }, options?: RequestOptions)",
            client, StringComparison.Ordinal);
        Assert.Contains("derived(query: Omit<DerivedQuery, \"baseField\">, options?: RequestOptions)", client, StringComparison.Ordinal);

        var results = await ReplayedResponses.RoundTripAsync(files, NestedScript, backend.Http);

        Assert.Equal(
            ["""["2 1 0"]""", """["4 3 0"]""", """["5 6"]""", """["7 0 8"]""", "\"/api/n/outer?In.A=1&Top=2\""],
            results.Select(r => r.GetRawText()));
    }
}
