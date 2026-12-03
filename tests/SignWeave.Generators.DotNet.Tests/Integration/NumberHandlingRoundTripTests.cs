using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #293, ADR 0042: <c>[JsonNumberHandling]</c> on a property or a type, and <c>NumberHandling</c>
/// in the options, make the server write numbers as strings (<c>WriteAsString</c>), and
/// <c>NaN</c> and the infinities as names (<c>AllowNamedFloatingPointLiterals</c>). The premise
/// pins what the real serializer does; the round trip runs the generated client against a
/// hosted backend, for REST and for a hub.
/// </summary>
public sealed class NumberHandlingRoundTripTests
{
    public sealed class Reading
    {
        [JsonNumberHandling(JsonNumberHandling.WriteAsString)] public int Count { get; set; }
        [JsonNumberHandling(JsonNumberHandling.AllowNamedFloatingPointLiterals)] public double Ratio { get; set; }
        [JsonNumberHandling(JsonNumberHandling.WriteAsString)] public List<long> Ids { get; set; } = [];
        public int Plain { get; set; }
    }

    [JsonNumberHandling(JsonNumberHandling.WriteAsString)]
    public class Totals
    {
        public decimal Sum { get; set; }
        public double Mean { get; set; }
        [JsonNumberHandling(JsonNumberHandling.Strict)] public int Kept { get; set; }
        public Reading? Inner { get; set; }
    }

    public sealed class TotalsWithout : Totals { public int Own { get; set; } }

    public class PlainBase { public int X { get; set; } }

    [JsonNumberHandling(JsonNumberHandling.WriteAsString)]
    public sealed class StringsBelow : PlainBase { public int Own { get; set; } }

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private static string Write<T>(T value, JsonSerializerOptions? options = null) => JsonSerializer.Serialize(value, options ?? Web);

    private static string Read<T>(string json, Func<T, object?> member, JsonSerializerOptions? options = null)
    {
        try
        {
            return string.Create(CultureInfo.InvariantCulture, $"{member(JsonSerializer.Deserialize<T>(json, options ?? Web)!)}");
        }
        catch (JsonException)
        {
            return "refused";
        }
    }

    [Fact]
    public void What_The_Serializer_Writes_And_Reads()
    {
        var writeAsString = new JsonSerializerOptions(JsonSerializerDefaults.Web) { NumberHandling = JsonNumberHandling.WriteAsString };
        var named = new JsonSerializerOptions(JsonSerializerDefaults.Web) { NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals };

        Assert.Equal(
            [
                // On a property: strings, a name for NaN, strings in a list; the others are numbers.
                """{"count":"7","ratio":"NaN","ids":["1","2"],"plain":3}""",
                """{"count":"7","ratio":1.5,"ids":[],"plain":0}""",
                // On a type: its numbers, not those of a member's own type, not one with Strict.
                """{"sum":"2","mean":"Infinity","kept":3,"inner":{"count":"0","ratio":0,"ids":[],"plain":0}}""",
                // Not inherited: a derived type without it writes numbers, its inherited members too.
                """{"own":4,"sum":2,"mean":1,"kept":3,"inner":null}""",
                // A derived type with it writes its inherited members as strings too.
                """{"own":"4","x":"5"}""",
                // In the options: every number, and NaN as a name even without named literals.
                """{"count":"7","ratio":"NaN","ids":["1","2"],"plain":"3"}""",
                """[1,"NaN","-Infinity"]""",
            ],
            [
                Write(new Reading { Count = 7, Ratio = double.NaN, Ids = [1, 2], Plain = 3 }),
                Write(new Reading { Count = 7, Ratio = 1.5 }),
                Write(new Totals { Sum = 2m, Mean = double.PositiveInfinity, Kept = 3, Inner = new Reading() }),
                Write(new TotalsWithout { Own = 4, Sum = 2m, Mean = 1, Kept = 3 }),
                Write(new StringsBelow { Own = 4, X = 5 }),
                Write(new Reading { Count = 7, Ratio = double.NaN, Ids = [1, 2], Plain = 3 }, writeAsString),
                Write(new[] { 1, double.NaN, double.NegativeInfinity }, named),
            ]);

        Assert.Equal(
            [
                // The attribute replaces the options' AllowReadingFromString: a number is read, a string is not.
                "8", "refused",
                // A property without it keeps the web defaults, which read both.
                "8", "8",
                // Named literals read a name and a number, not a number as a string.
                "NaN", "1.5", "refused",
                // Options that write strings without reading them refuse them.
                "refused", "8",
            ],
            [
                Read<Reading>("""{"count":8}""", r => r.Count),
                Read<Reading>("""{"count":"8"}""", r => r.Count),
                Read<Reading>("""{"plain":8}""", r => r.Plain),
                Read<Reading>("""{"plain":"8"}""", r => r.Plain),
                Read<Reading>("""{"ratio":"NaN"}""", r => r.Ratio),
                Read<Reading>("""{"ratio":1.5}""", r => r.Ratio),
                Read<Reading>("""{"ratio":"1.5"}""", r => r.Ratio),
                Read<Reading>("""{"plain":"8"}""", r => r.Plain, writeAsString),
                Read<Reading>("""{"plain":8}""", r => r.Plain, writeAsString),
            ]);
    }

    /// <summary>
    /// The controllers write named literals, the hubs every number as a string; the attributes
    /// on the types add strings where the options do not have them.
    /// </summary>
    internal const string Backend = """
        using System.Globalization;
        using System.Text.Json.Serialization;
        using Microsoft.AspNetCore.Builder;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.AspNetCore.SignalR;
        using Microsoft.Extensions.DependencyInjection;

        namespace Backend;

        public static class Startup
        {
            public static void Configure(IServiceCollection services)
            {
                services.AddControllers().AddJsonOptions(o => o.JsonSerializerOptions.NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals);
                services.AddSignalR().AddJsonProtocol(o => o.PayloadSerializerOptions.NumberHandling = JsonNumberHandling.WriteAsString);
            }

            public static void Map(WebApplication app) => app.MapHub<MetersHub>("/hubs/meters");
        }

        public sealed class Reading
        {
            [JsonNumberHandling(JsonNumberHandling.WriteAsString)] public int Count { get; set; }
            [JsonNumberHandling(JsonNumberHandling.AllowNamedFloatingPointLiterals)] public double Ratio { get; set; }
            [JsonNumberHandling(JsonNumberHandling.WriteAsString)] public List<long> Ids { get; set; } = [];
            public int Plain { get; set; }
            public double Level { get; set; }

            public override string ToString()
                => string.Create(CultureInfo.InvariantCulture, $"{Count} {Ratio} {string.Join(",", Ids)} {Plain} {Level}");
        }

        [JsonNumberHandling(JsonNumberHandling.WriteAsString)]
        public sealed class Totals
        {
            public decimal Sum { get; set; }
            public double Mean { get; set; }
            public string Label { get; set; } = "";
        }

        [ApiController, Route("api/readings")]
        public class ReadingsController : ControllerBase
        {
            [HttpGet] public Reading Get() => new() { Count = 7, Ratio = double.NaN, Ids = [1, 2], Plain = 3, Level = double.PositiveInfinity };

            [HttpGet("totals")] public Totals GetTotals() => new() { Sum = 2m, Mean = double.NegativeInfinity, Label = "t" };

            [HttpGet("levels")] public double[] Levels() => [double.NaN, 2];

            [HttpGet("count")] public int[] Counts() => [5];

            [HttpPost] public string[] Echo(Reading reading) => [reading.ToString()];
        }

        public sealed class Meter
        {
            public int Value { get; set; }
            public double Level { get; set; }

            public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Value} {Level}");
        }

        public interface IMeterEvents
        {
            Task Measured(Meter meter, int sequence);
        }

        public class MetersHub : Hub<IMeterEvents>
        {
            public Task Subscribe() => Clients.Caller.Measured(new Meter { Value = 4, Level = double.NaN }, 9);

            public string Echo(Meter meter) => meter.ToString();

            public Meter Copy(Meter meter) => meter;

            public int Count() => 11;

            // A type REST uses too: the hubs write its numbers with their own options (#293).
            public Reading Latest() => new() { Count = 5, Ratio = double.NaN, Ids = [4], Plain = 6, Level = double.NegativeInfinity };

            public string Take(Reading reading) => reading.ToString();
        }
        """;

    private static readonly Lazy<InlineDotNetClient> Client = new(() => InlineDotNetClient.Generate(Backend));

    private static readonly Lazy<InlineHubClient> Hubs = new(() => InlineHubClient.Generate(Backend));

    private static string Contracts => Client.Value.Files.Single(f => f.RelativePath == "Contracts.cs").Contents;

    [Fact]
    public void A_Property_Whose_Numbers_The_Options_Do_Not_Read_Says_How_To_Read_Them()
    {
        const string Strings = "[property: global::System.Text.Json.Serialization.JsonNumberHandling(global::System.Text.Json.Serialization.JsonNumberHandling.AllowReadingFromString | global::System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals)] ";

        Assert.Contains($"record Reading({Strings}int Count, double Ratio, {Strings}global::System.Collections.Generic.IList<long> Ids, int Plain, double Level)", Contracts, StringComparison.Ordinal);
        Assert.Contains($"record Totals({Strings}decimal Sum, {Strings}double Mean, string Label)", Contracts, StringComparison.Ordinal);
        // The hubs' type: the hub connection's options read its strings.
        Assert.Contains("record Meter(int Value, double Level)", Contracts, StringComparison.Ordinal);
    }

    [Fact]
    public void The_Options_Read_What_The_Server_Writes()
    {
        Assert.Contains(
            "NumberHandling = global::System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals,",
            Client.Value.Files.Single(f => f.RelativePath == "BackendClient.cs").Contents,
            StringComparison.Ordinal);
        Assert.Contains(
            "protocol.PayloadSerializerOptions.NumberHandling = global::System.Text.Json.Serialization.JsonNumberHandling.AllowReadingFromString | global::System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals;",
            Hubs.Value.Facade,
            StringComparison.Ordinal);
    }

    [Fact(Timeout = 30_000)]
    public async Task The_Client_Reads_The_Numbers_As_Written_And_Sends_Numbers()
    {
        await using var backend = await InlineBackend.HostAsync(Backend);

        dynamic reading = (await Client.Value.ResultAsync(backend, "ReadingsClient", "GetAsync")).Result!;
        Assert.Equal("7 NaN 1,2 3 Infinity", Describe(reading));

        dynamic totals = (await Client.Value.ResultAsync(backend, "ReadingsClient", "GetTotalsAsync")).Result!;
        Assert.Equal("2 -Infinity t", string.Create(CultureInfo.InvariantCulture, $"{(decimal)totals.Sum} {(double)totals.Mean} {(string)totals.Label}"));

        var levels = (IEnumerable<double>)(await Client.Value.ResultAsync(backend, "ReadingsClient", "LevelsAsync")).Result!;
        Assert.Equal("NaN,2", string.Join(",", levels.Select(DoubleText)));

        // The server reads the numbers the client writes.
        Assert.EndsWith("→ 7 NaN 1,2 3 Infinity", await Client.Value.CallAsync(backend, "ReadingsClient", "EchoAsync", (object)reading));
    }

    [Fact(Timeout = 30_000)]
    public async Task The_Hub_Connection_Reads_The_Hubs_Strings_And_Sends_Numbers()
    {
        await using var backend = await InlineBackend.HostAsync(Backend, listen: true);
        await using var facade = Hubs.Value.Connect(backend);
        var meters = InlineHubClient.Hub(facade, "Meters");
        var measured = InlineHubClient.Next(meters, "OnMeasured");

        await meters.SubscribeAsync();
        var received = await measured;
        Assert.Equal(11, (int)await meters.CountAsync());

        var meter = Activator.CreateInstance(Hubs.Value.Type("Meter"), 6, 2.0)!;
        Assert.Equal("6 2", (string)await meters.EchoAsync((dynamic)meter));
        Assert.Equal("Meter { Value = 6, Level = 2 }", $"{await meters.CopyAsync((dynamic)meter)}");
        Assert.StartsWith("Meter { Value = 4, Level = NaN }", received, StringComparison.Ordinal);
        Assert.EndsWith("9", received, StringComparison.Ordinal);
    }

    [Fact]
    public void A_Type_REST_And_The_Hubs_Write_Differently_Keeps_Its_Hub_Methods()
    {
        // Each side's options read its own numbers, and a member's attribute is the same on both
        // sides, so the .NET client needs no warning here (#293). The TypeScript family has one
        // type for both and leaves the hub methods out with SW3022.
        Assert.DoesNotContain(Hubs.Value.Diagnostics, d => d.Code == "SW3022");
        var hubs = string.Concat(Hubs.Value.Files.Select(f => f.Contents));
        Assert.Contains("LatestAsync", hubs, StringComparison.Ordinal);
        Assert.Contains("TakeAsync", hubs, StringComparison.Ordinal);
    }

    [Fact(Timeout = 30_000)]
    public async Task A_Type_REST_And_The_Hubs_Write_Differently_Round_Trips_On_Both()
    {
        await using var backend = await InlineBackend.HostAsync(Backend, listen: true);
        await using var facade = Hubs.Value.Connect(backend);
        var meters = InlineHubClient.Hub(facade, "Meters");

        // The hubs write every number as a string: "6", "-Infinity", and the options read them.
        dynamic latest = await meters.LatestAsync();
        Assert.Equal("5 NaN 4 6 -Infinity", Describe(latest));
        // The client sends plain numbers, which the hubs read. (An infinity in Level the hubs
        // could not read: their options do not allow names, which ADR 0042 leaves as it is.)
        var sent = Activator.CreateInstance(Hubs.Value.Type("Reading"), 5, double.NaN, new List<long> { 4 }, 6, 1.5)!;
        Assert.Equal("5 NaN 4 6 1.5", (string)await meters.TakeAsync((dynamic)sent));
        // REST writes the same type with plain numbers: The_Client_Reads_The_Numbers_As_Written_And_Sends_Numbers.
    }

    private static string Describe(dynamic reading)
        => $"{(int)reading.Count} {DoubleText((double)reading.Ratio)} {string.Join(",", (IEnumerable<long>)reading.Ids)} {(int)reading.Plain} {DoubleText((double)reading.Level)}";

    private static string DoubleText(double value) => value.ToString(CultureInfo.InvariantCulture);
}
