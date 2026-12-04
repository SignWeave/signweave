using System.Text.Json;
using System.Text.Json.Serialization;
using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #293, ADR 0042: the serializer writes and reads a field with <c>[JsonInclude]</c>, of any
/// accessibility, every public field where the options have <c>IncludeFields</c>, and a
/// non-public property with <c>[JsonInclude]</c>. A <c>readonly</c> field is written and not read.
/// The premise pins what the real serializer does; the round trip runs the generated client
/// against a hosted backend.
/// </summary>
public sealed class JsonFieldRoundTripTests
{
    public sealed class Point
    {
        public int X;
        [JsonInclude] private int _secret = 7;
        public readonly int Fixed = 3;
        [JsonInclude] internal string Note = "n";
        [JsonIgnore] public int Hidden;
        public static int Static;
        [JsonInclude] private string Code { get; set; } = "c";

        public Point Set(int secret, string code)
        {
            _secret = secret;
            Code = code;
            return this;
        }

        public override string ToString() => $"{X} {_secret} {Fixed} {Note} {Hidden} {Code}";
    }

    private static string Write(JsonSerializerOptions options)
        => JsonSerializer.Serialize(new Point { X = 1, Note = "m", Hidden = 5 }.Set(9, "d"), options);

    private static string Read(string json, JsonSerializerOptions options)
        => $"{JsonSerializer.Deserialize<Point>(json, options)}";

    [Fact]
    public void What_The_Serializer_Writes_And_Reads()
    {
        var plain = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var fields = new JsonSerializerOptions(JsonSerializerDefaults.Web) { IncludeFields = true };
        const string Json = """{"x":2,"_secret":8,"fixed":4,"note":"o","hidden":6,"code":"e"}""";

        Assert.Equal(
            [
                // Properties first, then fields.
                """{"code":"d","_secret":9,"note":"m"}""",
                """{"code":"d","x":1,"_secret":9,"fixed":3,"note":"m"}""",
                // The readonly field and the ignored one keep what the object has.
                "0 8 3 o 0 e",
                "2 8 3 o 0 e",
            ],
            [Write(plain), Write(fields), Read(Json, plain), Read(Json, fields)]);
    }

    internal const string Backend = """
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
            public static int Static;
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

    private static readonly Lazy<InlineDotNetClient> Client = new(() => InlineDotNetClient.Generate(Backend));

    [Fact]
    public void The_Record_Has_The_Fields_On_The_Wire()
    {
        var contracts = Client.Value.Files.Single(f => f.RelativePath == "Contracts.cs").Contents;

        Assert.Contains("record Point(int X, int _secret, int Fixed, string Note, string Code)", contracts, StringComparison.Ordinal);
    }

    [Fact(Timeout = 30_000)]
    public async Task The_Fields_Round_Trip()
    {
        await using var backend = await InlineBackend.HostAsync(Backend);

        var (_, point) = await Client.Value.ResultAsync(backend, "PointsClient", "GetAsync");
        Assert.Equal("Point { X = 1, _secret = 9, Fixed = 3, Note = m, Code = d }", $"{point}");

        // The server reads every field but the readonly one.
        Assert.EndsWith("→ 1 9 3 m 0 d", await Client.Value.CallAsync(backend, "PointsClient", "EchoAsync", point));
    }

    // Model binding sets public properties only: a record that is only bound from a query or a
    // form has no fields in the client (#293).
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

    // The premise, measured: model binding sets no field and no non-public property, even when
    // the request has a key for it, in a query and in a form.
    [Fact(Timeout = 30_000)]
    public async Task Model_Binding_Sets_No_Field_And_No_Non_Public_Property()
    {
        await using var backend = await InlineBackend.HostAsync(BoundBackend);
        var keys = new Dictionary<string, string> { ["PublicField"] = "5", ["_secret"] = "6", ["Hidden"] = "7", ["Page"] = "1" };

        var query = await backend.Http.GetStringAsync("/api/filters?" + string.Join("&", keys.Select(k => $"{k.Key}={k.Value}")));
        using var response = await backend.Http.PostAsync("/api/filters", new FormUrlEncodedContent(keys));
        var form = await response.Content.ReadAsStringAsync();

        Assert.Equal("""["0 0 0 1"]""", query);
        Assert.Equal("""["0 0 0 1"]""", form);
    }

    [Fact(Timeout = 30_000)]
    public async Task A_Query_And_A_Form_Have_No_Fields()
    {
        var client = InlineDotNetClient.Generate(BoundBackend);
        Assert.Equal(
            "public sealed record Filter(int Page);",
            client.Files.Single(f => f.RelativePath == "Contracts.cs").Contents.Split('\n').Single(l => l.Contains("record Filter", StringComparison.Ordinal)));

        await using var backend = await InlineBackend.HostAsync(BoundBackend);
        var filter = client.Create("Filter", 2);
        Assert.EndsWith("→ 0 0 0 2", await client.CallAsync(backend, "FiltersClient", "QueryAsync", filter));
        // A form has a type of its own, made of the properties model binding sets.
        Assert.EndsWith("→ 0 0 0 3", await client.CallAsync(backend, "FiltersClient", "FormAsync", client.Create("FiltersFormForm", 3)));
    }

    // A record that is a query, a form and a JSON body (#293): its constructor takes what model
    // binding sets, as before the fields were on the wire, so a call that compiled then still
    // does. The fields are init properties a JSON body sends when they are set.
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
            public int PublicField = 8;
            [JsonInclude] private int Hidden { get; set; } = 9;

            public override string ToString() => $"{Page} {PublicField} {Hidden}";
        }

        [ApiController, Route("api/both")]
        public class BothController : ControllerBase
        {
            [HttpGet] public string[] Query([FromQuery] Both both) => [both.ToString()];

            [HttpPost("form")] public string[] Form([FromForm] Both both) => [both.ToString()];

            [HttpPost] public string[] Body(Both both) => [both.ToString()];
        }
        """;

    [Fact(Timeout = 30_000)]
    public async Task A_Record_That_Is_Also_A_Body_Takes_Only_What_Model_Binding_Sets()
    {
        var client = InlineDotNetClient.Generate(SharedBackend);
        var contracts = client.Files.Single(f => f.RelativePath == "Contracts.cs").Contents;
        Assert.Contains(
            "public sealed record Both(int Page)\n{\n"
            + "    [global::System.Text.Json.Serialization.JsonIgnore(Condition = global::System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public int? PublicField { get; init; }\n"
            + "    [global::System.Text.Json.Serialization.JsonIgnore(Condition = global::System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public int? Hidden { get; init; }\n}\n",
            contracts, StringComparison.Ordinal);

        await using var backend = await InlineBackend.HostAsync(SharedBackend);
        Assert.EndsWith("→ 2 8 9", await client.CallAsync(backend, "BothClient", "QueryAsync", client.Create("Both", 2)));
        Assert.EndsWith("→ 3 8 9", await client.CallAsync(backend, "BothClient", "FormAsync", client.Create("BothFormForm", 3)));

        // A body without the fields leaves their keys out: the server keeps its own values.
        Assert.EndsWith("→ 4 8 9", await client.CallAsync(backend, "BothClient", "BodyAsync", client.Create("Both", 4)));
        var withFields = client.Create("Both", 5);
        withFields.GetType().GetProperty("PublicField")!.SetValue(withFields, 6);
        withFields.GetType().GetProperty("Hidden")!.SetValue(withFields, 7);
        Assert.EndsWith("→ 5 6 7", await client.CallAsync(backend, "BothClient", "BodyAsync", withFields));
    }

    // A hierarchy (#293): the derived record is a query object and a body, and its base has a
    // field. A field the server demands in a body is in a record that is a query object as well.
    private const string HierarchyBackend = """
        using System.Text.Json.Serialization;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.Extensions.DependencyInjection;

        namespace Backend;

        public static class Startup
        {
            public static void Configure(IServiceCollection services)
                => services.AddControllers().AddJsonOptions(o => o.JsonSerializerOptions.IncludeFields = true);
        }

        public class BaseQuery
        {
            public int Page { get; set; }
            public int BaseField = 8;
        }

        public sealed class DerivedQuery : BaseQuery
        {
            public int Extra { get; set; }

            public override string ToString() => $"{Page} {BaseField} {Extra}";
        }

        public sealed class Demanding
        {
            public int Page { get; set; }
            [JsonRequired] public int Needed;

            public override string ToString() => $"{Page} {Needed}";
        }

        [ApiController, Route("api/h")]
        public class HController : ControllerBase
        {
            [HttpGet("derived")] public string[] Query([FromQuery] DerivedQuery query) => [query.ToString()];

            [HttpPost("derived")] public string[] Body(DerivedQuery query) => [query.ToString()];

            [HttpGet("demanding")] public string[] DemandingQuery([FromQuery] Demanding query) => [query.ToString()];

            [HttpPost("demanding")] public string[] DemandingBody(Demanding body) => [body.ToString()];
        }
        """;

    [Fact(Timeout = 30_000)]
    public async Task A_Base_Of_A_Query_Object_Has_Its_Fields_As_Init_Properties()
    {
        var client = InlineDotNetClient.Generate(HierarchyBackend);
        var contracts = client.Files.Single(f => f.RelativePath == "Contracts.cs").Contents;
        // As before the fields were on the wire: the derived record passes on only what model binding sets.
        Assert.Contains("public sealed record DerivedQuery(int Page, int Extra) : BaseQuery(Page);", contracts, StringComparison.Ordinal);
        Assert.Contains(
            "public record BaseQuery(int Page)\n{\n"
            + "    [global::System.Text.Json.Serialization.JsonIgnore(Condition = global::System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public int? BaseField { get; init; }\n}\n",
            contracts, StringComparison.Ordinal);

        await using var backend = await InlineBackend.HostAsync(HierarchyBackend);
        Assert.EndsWith("→ 1 8 3", await client.CallAsync(backend, "HClient", "QueryAsync", client.Create("DerivedQuery", 1, 3)));
        Assert.EndsWith("→ 2 8 4", await client.CallAsync(backend, "HClient", "BodyAsync", client.Create("DerivedQuery", 2, 4)));
        var withField = client.Create("DerivedQuery", 5, 6);
        withField.GetType().GetProperty("BaseField")!.SetValue(withField, 7);
        Assert.EndsWith("→ 5 7 6", await client.CallAsync(backend, "HClient", "BodyAsync", withField));
    }

    // A member the server demands stays an init property that may be null, not a `required` one:
    // the query call, which never sends it, would no longer compile (CS9035). Its doc says so,
    // and the server refuses a body without it, as it did before the field was on the wire.
    [Fact(Timeout = 30_000)]
    public async Task A_Demanded_Field_Of_A_Query_Object_Is_An_Init_Property_That_Says_The_Body_Needs_It()
    {
        var client = InlineDotNetClient.Generate(HierarchyBackend);
        var contracts = client.Files.Single(f => f.RelativePath == "Contracts.cs").Contents;
        Assert.Contains(
            "public sealed record Demanding(int Page)\n{\n"
            + "    /// <summary>The server requires this member in a JSON body and answers 400 without it. A query or a form never sends it.</summary>\n"
            + "    [global::System.Text.Json.Serialization.JsonIgnore(Condition = global::System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public int? Needed { get; init; }\n}\n",
            contracts, StringComparison.Ordinal);

        await using var backend = await InlineBackend.HostAsync(HierarchyBackend);
        Assert.EndsWith("→ 1 0", await client.CallAsync(backend, "HClient", "DemandingQueryAsync", client.Create("Demanding", 1)));
        // The ApiException of EnsureSuccess() (#297), an HttpRequestException.
        var refused = await Assert.ThrowsAnyAsync<HttpRequestException>(() => client.CallAsync(backend, "HClient", "DemandingBodyAsync", client.Create("Demanding", 2)));
        Assert.Equal(400, refused.GetType().GetProperty("Status")!.GetValue(refused));
        var withField = client.Create("Demanding", 3);
        withField.GetType().GetProperty("Needed")!.SetValue(withField, 4);
        Assert.EndsWith("→ 3 4", await client.CallAsync(backend, "HClient", "DemandingBodyAsync", withField));
    }
}
