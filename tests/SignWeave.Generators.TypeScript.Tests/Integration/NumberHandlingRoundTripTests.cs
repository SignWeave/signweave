using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #293, ADR 0042, for the TypeScript family: a number the server writes as a string is a
/// <c>`${number}`</c>, and a <c>double</c> it may write as a name has the names, in what the
/// client receives. What it sends stays <c>number</c>, which the server always reads. What the
/// serializer does is pinned by the test of the same name in the .NET generator's tests.
/// </summary>
public sealed class NumberHandlingRoundTripTests
{
    private const string Backend = """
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
        }
        """;

    private static readonly Lazy<IReadOnlyList<EmittedFile>> Files = new(() => RecordedRequests.Generate(InlineBackend.Compile(Backend)));

    private static string File(string path) => Files.Value.Single(f => f.RelativePath == path).Contents.Replace("\r\n", "\n", StringComparison.Ordinal);

    private const string Named = "number | \"NaN\" | \"Infinity\" | \"-Infinity\"";

    private const string NamedString = "`${number}` | \"NaN\" | \"Infinity\" | \"-Infinity\"";

    [Fact]
    public void A_Received_Number_Is_As_The_Server_Writes_It_And_A_Sent_One_Is_A_Number()
    {
        var schema = File("schema.ts");

        Assert.Contains($"export interface Reading {{\n    count: `${{number}}`;\n    ratio: {Named};\n    ids: `${{number}}`[];\n    plain: number;\n    level: {Named};\n}}\n", schema, StringComparison.Ordinal);
        Assert.Contains("export interface ReadingInput {\n    count: number;\n    ratio: number;\n    ids?: number[];\n    plain: number;\n    level: number;\n}\n", schema, StringComparison.Ordinal);
        Assert.Contains($"export interface Totals {{\n    sum: `${{number}}`;\n    mean: {NamedString};\n    label: string;\n}}\n", schema, StringComparison.Ordinal);
        // A type only the hubs use has the hubs' strings.
        Assert.Contains($"export interface Meter {{\n    value: `${{number}}`;\n    level: {NamedString};\n}}\n", schema, StringComparison.Ordinal);
        Assert.Contains("export interface MeterInput {\n    value: number;\n    level: number;\n}\n", schema, StringComparison.Ordinal);
    }

    [Fact]
    public void A_Body_And_A_Hub_Result_Have_Their_Options_Numbers()
    {
        var rest = File("rest-client.ts");
        var hub = File("hub-client.ts");

        Assert.Contains($"levels(options?: RequestOptions): Promise<ApiResponse<200, ({Named})[]> | UnexpectedResponse>;", rest, StringComparison.Ordinal);
        // An int is no double: named literals leave it a number.
        Assert.Contains("counts(options?: RequestOptions): Promise<ApiResponse<200, number[]> | UnexpectedResponse>;", rest, StringComparison.Ordinal);
        Assert.Contains("count(): Promise<`${number}`>;", hub, StringComparison.Ordinal);
        Assert.Contains("onMeasured(handler: (meter: Meter, sequence: `${number}`) => void): Unsubscribe;", hub, StringComparison.Ordinal);
        Assert.Contains("copy(meter: MeterInput): Promise<Meter>;", hub, StringComparison.Ordinal);
    }

    private const string Script = """
        import { createReadingsClient } from "./rest-client";
        import { adapter } from "./recorder";
        import { ok } from "./runtime/http-adapter";

        async function main(): Promise<void> {
            const readings = createReadingsClient(adapter);
            const reading = await ok(readings.get());
            const count: `${number}` = reading.count;
            const ratio: number | "NaN" | "Infinity" | "-Infinity" = reading.ratio;
            console.log("RESULT " + JSON.stringify({ count, ratio, ids: reading.ids, plain: reading.plain, level: reading.level }));
            console.log("RESULT " + JSON.stringify(await ok(readings.getTotals())));
            console.log("RESULT " + JSON.stringify(await ok(readings.levels())));
            console.log("RESULT " + JSON.stringify(await ok(readings.echo({ count: 8, ratio: 0.5, ids: [3], plain: 4, level: 1 }))));
        }

        void main();
        """;

    [TypeScriptFact]
    public async Task The_Client_Reads_What_The_Backend_Writes_And_Sends_Numbers()
    {
        await using var backend = await InlineBackend.HostAsync(Backend);

        var results = await ReplayedResponses.RoundTripAsync(Files.Value, Script, backend.Http);

        Assert.Equal(
            [
                """{"count":"7","ratio":"NaN","ids":["1","2"],"plain":3,"level":"Infinity"}""",
                """{"sum":"2","mean":"-Infinity","label":"t"}""",
                """["NaN",2]""",
                """["8 0.5 3 4 1"]""",
            ],
            results.Select(r => r.GetRawText()));
    }

    private const string TakenBackend = """
        using System.Text.Json.Serialization;
        using Microsoft.AspNetCore.Builder;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.Extensions.DependencyInjection;

        namespace Backend;

        public static class Startup
        {
            public static void Configure(IServiceCollection services) => services.AddControllers();

            public static void Map(WebApplication app) { }
        }

        public sealed class Money
        {
            [JsonNumberHandling(JsonNumberHandling.WriteAsString)] public decimal Amount { get; set; }
        }

        public sealed class MoneyInput
        {
            public string Currency { get; set; } = "";
        }

        [ApiController, Route("api/money")]
        public class MoneyController : ControllerBase
        {
            [HttpPost] public Money Add(Money money) => new() { Amount = money.Amount + 1 };

            [HttpPost("currency")] public string[] Currency(MoneyInput input) => [input.Currency];
        }
        """;

    [TypeScriptFact]
    public async Task A_Request_Shape_Whose_Name_A_Type_Has_Takes_A_Free_Name()
    {
        // A number written as a string gives Money two shapes; the name MoneyInput is the
        // backend's own class, so the request shape of Money is MoneyInput_ (#293).
        var files = RecordedRequests.Generate(InlineBackend.Compile(TakenBackend));
        var schema = files.Single(f => f.RelativePath == "schema.ts").Contents.Replace("\r\n", "\n", StringComparison.Ordinal);
        var rest = files.Single(f => f.RelativePath == "rest-client.ts").Contents.Replace("\r\n", "\n", StringComparison.Ordinal);

        Assert.Contains("export interface Money {\n    amount: `${number}`;\n}\n", schema, StringComparison.Ordinal);
        Assert.Contains("export interface MoneyInput_ {\n    amount: number;\n}\n", schema, StringComparison.Ordinal);
        Assert.Contains("export interface MoneyInput {\n    currency?: string;\n}\n", schema, StringComparison.Ordinal);
        Assert.Contains("add(body: MoneyInput_, options?: RequestOptions): Promise<ApiResponse<200, Money> | UnexpectedResponse>;", rest, StringComparison.Ordinal);
        Assert.Contains("currency(body: MoneyInput, options?: RequestOptions)", rest, StringComparison.Ordinal);

        await using var backend = await InlineBackend.HostAsync(TakenBackend);
        var results = await ReplayedResponses.RoundTripAsync(
            files,
            """
            import { createMoneyClient } from "./rest-client";
            import { adapter } from "./recorder";
            import { ok } from "./runtime/http-adapter";

            async function main(): Promise<void> {
                const money = createMoneyClient(adapter);
                console.log("RESULT " + JSON.stringify(await ok(money.add({ amount: 2 }))));
                console.log("RESULT " + JSON.stringify(await ok(money.currency({ currency: "EUR" }))));
            }

            void main();
            """,
            backend.Http);

        Assert.Equal(["""{"amount":"3"}""", """["EUR"]"""], results.Select(r => r.GetRawText()));
    }

    [TypeScriptFact]
    public async Task The_Hub_Client_Reads_The_Hubs_Strings_And_Sends_Numbers()
    {
        var lines = await HubRoundTrip.RunAsync(
            Backend,
            """
            import { createMetersHubClient } from "./hub-client";
            import type { Meter } from "./schema";
            """,
            """
            const connection = connect("/hubs/meters");
            const hub = createMetersHubClient(connection);
            const measured = new Promise<[Meter, `${number}`]>(resolve => hub.onMeasured((meter, sequence) => resolve([meter, sequence])));
            await connection.start();
            await hub.subscribe();
            const [meter, sequence] = await measured;
            print(JSON.stringify(meter), sequence);
            const count: `${number}` = await hub.count();
            print(count);
            print(await hub.echo({ value: 6, level: 2 }));
            print(JSON.stringify(await hub.copy({ value: 6, level: 2 })));
            """);

        Assert.Equal(["""{"value":"4","level":"NaN"} 9""", "11", "6 2", """{"value":"6","level":"2"}"""], lines);
    }
}
