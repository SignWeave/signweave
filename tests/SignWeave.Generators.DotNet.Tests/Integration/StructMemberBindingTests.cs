using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #276: how model binding reads a member of a query object, and a field of a form, whose type is
/// a struct of the backend, next to one whose type is a class: by its members under dot notation
/// (<c>P.X=1&amp;P.Y=2</c>), as one value through a type converter or <c>IParsable</c>
/// (<c>P=1,2</c>), or not at all. Asked of a hosted backend under <c>[ApiController]</c>.
/// </summary>
public sealed class StructMemberBindingTests
{
    internal const string Backend = """
        using System.ComponentModel;
        using System.Diagnostics.CodeAnalysis;
        using System.Globalization;
        using Microsoft.AspNetCore.Mvc;

        namespace Backend;

        public struct Point { public int X { get; set; } public int Y { get; set; } public override string ToString() => $"{X},{Y}"; }
        public record struct Spot(int X, int Y) { public override string ToString() => $"{X},{Y}"; }
        public readonly record struct Pair(int X, int Y) : IParsable<Pair>
        {
            public static Pair Parse(string s, IFormatProvider? provider) => TryParse(s, provider, out var p) ? p : throw new FormatException();
            public static bool TryParse([NotNullWhen(true)] string? s, IFormatProvider? provider, out Pair result)
            {
                var parts = (s ?? "").Split(',');
                result = parts.Length == 2 && int.TryParse(parts[0], out var x) && int.TryParse(parts[1], out var y) ? new Pair(x, y) : default;
                return parts.Length == 2;
            }
            public override string ToString() => $"{X},{Y}";
        }
        [TypeConverter(typeof(DotConverter))]
        public struct Dot { public int X { get; set; } public int Y { get; set; } public override string ToString() => $"{X},{Y}"; }
        public class DotConverter : TypeConverter
        {
            public override bool CanConvertFrom(ITypeDescriptorContext? context, Type sourceType) => sourceType == typeof(string);
            public override object? ConvertFrom(ITypeDescriptorContext? context, CultureInfo? culture, object value)
            {
                var parts = ((string)value).Split(',');
                return new Dot { X = int.Parse(parts[0]), Y = int.Parse(parts[1]) };
            }
        }
        public class Box { public int X { get; set; } public int Y { get; set; } public override string ToString() => $"{X},{Y}"; }

        public class WithPoint { public Point P { get; set; } public int Z { get; set; } }
        public class WithNullablePoint { public Point? P { get; set; } public int Z { get; set; } }
        public class WithSpot { public Spot P { get; set; } public int Z { get; set; } }
        public class WithPair { public Pair P { get; set; } public int Z { get; set; } }
        public class WithDot { public Dot P { get; set; } public int Z { get; set; } }
        public class WithBox { public Box P { get; set; } = new(); public int Z { get; set; } }

        [ApiController, Route("api/structs")]
        public class StructsController : ControllerBase
        {
            [HttpGet("point")] public string[] Point([FromQuery] WithPoint v) => [$"{v.P}"];
            [HttpGet("nullable")] public string[] Nullable([FromQuery] WithNullablePoint v) => [$"{v.P?.ToString() ?? "null"}"];
            [HttpGet("spot")] public string[] Spot([FromQuery] WithSpot v) => [$"{v.P}"];
            [HttpGet("pair")] public string[] Pair([FromQuery] WithPair v) => [$"{v.P}"];
            [HttpGet("dot")] public string[] Dot([FromQuery] WithDot v) => [$"{v.P}"];
            [HttpGet("box")] public string[] Box([FromQuery] WithBox v) => [$"{v.P}"];
            [HttpPost("point")] public string[] PointForm([FromForm] WithPoint v) => [$"{v.P}"];
            [HttpPost("pair")] public string[] PairForm([FromForm] WithPair v) => [$"{v.P}"];
            [HttpPost("box")] public string[] BoxForm([FromForm] WithBox v) => [$"{v.P}"];
        }
        """;

    private static async Task<string> Answer(InlineBackend backend, string method, string path, string query)
    {
        using var request = method == "GET"
            ? new HttpRequestMessage(HttpMethod.Get, $"/api/structs/{path}?Z=1{query}")
            : new HttpRequestMessage(HttpMethod.Post, $"/api/structs/{path}") { Content = Form(query) };
        using var response = await backend.Http.SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();
        return response.IsSuccessStatusCode ? body.Trim('[', ']').Trim('"') : $"{(int)response.StatusCode}";
    }

    private static MultipartFormDataContent Form(string query)
    {
        var form = new MultipartFormDataContent { { new StringContent("1"), "Z" } };
        foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
            form.Add(new StringContent(pair.Split('=')[1]), pair.Split('=')[0]);
        return form;
    }

    [Fact]
    public async Task How_A_Struct_Member_Is_Bound()
    {
        await using var backend = await InlineBackend.HostAsync(Backend);

        var lines = new List<string>();
        foreach (var (method, path) in new[] { ("GET", "point"), ("GET", "nullable"), ("GET", "spot"), ("GET", "pair"), ("GET", "dot"), ("GET", "box"), ("POST", "point"), ("POST", "pair"), ("POST", "box") })
            lines.Add($"{method} {path}: none {await Answer(backend, method, path, "")} | members {await Answer(backend, method, path, "&P.X=1&P.Y=2")} | value {await Answer(backend, method, path, "&P=1,2")}");

        // A struct is never bound member by member: the binder sets the members of a copy, which
        // is lost, so the member keeps its default (null for Point?) whatever is sent. One the
        // backend parses itself (IParsable, a type converter) is read from one value in its own
        // text. A class is bound by its members, in dot notation.
        var actual = string.Join("\n", lines);
        Assert.True(actual == """
            GET point: none 0,0 | members 0,0 | value 0,0
            GET nullable: none null | members null | value null
            GET spot: none 0,0 | members 0,0 | value 0,0
            GET pair: none 0,0 | members 0,0 | value 1,2
            GET dot: none 0,0 | members 0,0 | value 1,2
            GET box: none 0,0 | members 1,2 | value 0,0
            POST point: none 0,0 | members 0,0 | value 0,0
            POST pair: none 0,0 | members 0,0 | value 1,2
            POST box: none 0,0 | members 1,2 | value 0,0
            """, actual);
    }

    private const string Shapes = """
        using Microsoft.AspNetCore.Mvc;

        namespace Backend;

        public struct Point { public int X { get; set; } public int Y { get; set; } }
        public class Box { public int X { get; set; } public int Y { get; set; } }
        public class ShapeFilter { public Point P { get; init; } public Point? Q { get; init; } public Box B { get; init; } = new(); public int Z { get; init; } }

        [ApiController, Route("api/shapes")]
        public class ShapesController : ControllerBase
        {
            [HttpGet] public string[] Find([FromQuery] ShapeFilter filter) => [$"{filter.B.X},{filter.B.Y} {filter.Z}"];
        }
        """;

    [Fact]
    public async Task A_Struct_Member_Is_Not_Part_Of_The_Request_And_A_Class_Member_Is_Sent_By_Its_Members()
    {
        var client = InlineDotNetClient.Generate(Shapes);
        await using var backend = await InlineBackend.HostAsync(Shapes);

        Assert.Equal(["filter.P", "filter.Q"], client.Diagnostics.Where(d => d.Code == "SW2007").Select(d => d.Message.Split('\'')[1]).Order(StringComparer.Ordinal));
        Assert.Contains("public sealed record ShapeFilter(Box B, int Z);", client.Files.Single(f => f.RelativePath == "Contracts.cs").Contents);
        Assert.Equal("GET /api/shapes?B.X=1&B.Y=2&Z=3 → 1,2 3", await client.CallAsync(backend, "ShapesClient", "FindAsync", client.Create("ShapeFilter", client.Create("Box", 1, 2), 3)));
    }
}
