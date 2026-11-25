using System.Text.Json;
using Microsoft.AspNetCore.SignalR.Client;
using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #62, the premise: what a hosted hub writes and reads with the JSON hub protocol, next to
/// what a controller of the same backend writes and reads, under the framework's defaults and
/// under options that configure one of the two. The hub is reached with a connection of the
/// test's own, whose results are read as raw JSON (<see cref="JsonElement"/>) and whose
/// arguments are raw JSON too, so the client's options play no part. No generated client is
/// involved.
/// </summary>
public sealed class SignalRJsonPremiseTests
{
    private static string Backend(string configure) => """
        using System.Text.Json;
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
        """ + configure + """

            }

            public static void Map(WebApplication app) => app.MapHub<PayloadHub>("/hubs/payload");
        }

        public enum Mood { Calm, VeryLoud }

        public sealed class Payload
        {
            public string FirstName { get; set; } = "";
            public Mood Mood { get; set; }
            public string? Note { get; set; }
            public int Count { get; set; }
            public byte[] Bytes { get; set; } = [];
            public DateTime At { get; set; }
            public Dictionary<string, int> Scores { get; set; } = new();

            public static Payload Sample() => new()
            {
                FirstName = "Ann",
                Mood = Mood.VeryLoud,
                Bytes = [1, 2],
                At = new DateTime(2024, 1, 2, 3, 4, 5, DateTimeKind.Utc),
                Scores = new() { ["KeyOne"] = 1 },
            };

            public string Describe() => $"{FirstName}|{Mood}|{Note ?? "null"}|{Count}";
        }

        public class PayloadHub : Hub
        {
            public Payload Sample() => Payload.Sample();
            public string Read(Payload payload) => payload.Describe();
        }

        [ApiController]
        [Route("api/payload")]
        public class PayloadController : ControllerBase
        {
            [HttpGet] public Payload Get() => Payload.Sample();
            [HttpPost] public string Post(Payload payload) => payload.Describe();
        }
        """;

    private const string Defaults = """
                services.AddControllers();
                services.AddSignalR();
        """;

    private const string RestConfigured = """
                services.AddControllers().AddJsonOptions(o =>
                {
                    o.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower;
                    o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter());
                    o.JsonSerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
                });
                services.AddSignalR();
        """;

    private const string HubConfigured = """
                services.AddControllers();
                services.AddSignalR().AddJsonProtocol(o =>
                {
                    o.PayloadSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower;
                    o.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter());
                    o.PayloadSerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
                });
        """;

    private const string HubOnly = """
                services.AddSignalR();
        """;

    /// <summary>What both surfaces write for <c>Payload.Sample()</c>, and what each reads of the payloads.</summary>
    private static async Task<string[]> ObserveAsync(string configure)
    {
        var source = Backend(configure);
        await using var backend = await InlineBackend.HostAsync(source, listen: true);
        await using var connection = await InlineHubClient.ConnectAsync(backend, "hubs/payload");

        var lines = new List<string>
        {
            "hub writes:  " + (await connection.InvokeAsync<JsonElement>("Sample")).GetRawText(),
            "rest writes: " + (await backend.GetAsync("api/payload"))[4..],
        };

        foreach (var json in Reads)
        {
            var element = JsonDocument.Parse(json).RootElement;
            string hub;
            try
            {
                hub = await connection.InvokeAsync<string>("Read", element);
            }
            catch (Microsoft.AspNetCore.SignalR.HubException e)
            {
                hub = "error: " + e.Message;
            }

            var rest = await backend.SendAsync("POST", "api/payload", json);
            lines.Add($"{json} -> hub {hub}; rest {rest}");
        }

        return [.. lines];
    }

    private static readonly string[] Reads =
    [
        """{"firstName":"a","mood":1,"count":5}""",
        """{"FirstName":"a","Mood":1,"Count":5}""",
        """{"first_name":"a","mood":1,"count":5}""",
        """{"firstName":"a","mood":"VeryLoud"}""",
        """{"firstName":"a","count":"5"}""",
        """{}""",
    ];

    // What the web defaults write, which the controllers have in three of the four backends.
    private const string Camel = """{"firstName":"Ann","mood":1,"note":null,"count":0,"bytes":"AQI=","at":"2024-01-02T03:04:05Z","scores":{"KeyOne":1}}""";

    // SnakeCaseLower, a JsonStringEnumConverter and WhenWritingNull.
    private const string Snake = """{"first_name":"Ann","mood":"VeryLoud","count":0,"bytes":"AQI=","at":"2024-01-02T03:04:05Z","scores":{"KeyOne":1}}""";

    /// <summary>
    /// The hub protocol's defaults are the web defaults in what a client sees: camelCase names
    /// read without regard to case, enums as numbers, every property written (a null as null),
    /// bytes as Base64, dates in ISO 8601, dictionary keys as they are, a missing key read as
    /// the default. They differ in one thing only, which no generated type names: a controller
    /// reads a number from a string (the web defaults' AllowReadingFromString), a hub refuses it.
    /// </summary>
    [Fact(Timeout = 60_000)]
    public async Task Under_The_Defaults_A_Hub_Writes_And_Reads_What_A_Controller_Does()
    {
        Assert.Equal(
            [
                "hub writes:  " + Camel,
                "rest writes: " + Camel,
                """{"firstName":"a","mood":1,"count":5} -> hub a|VeryLoud|null|5; rest 200 a|VeryLoud|null|5""",
                """{"FirstName":"a","Mood":1,"Count":5} -> hub a|VeryLoud|null|5; rest 200 a|VeryLoud|null|5""",
                """{"first_name":"a","mood":1,"count":5} -> hub |VeryLoud|null|5; rest 200 |VeryLoud|null|5""",
                """{"firstName":"a","mood":"VeryLoud"} -> hub error: Failed to invoke 'Read' due to an error on the server.; rest 400""",
                """{"firstName":"a","count":"5"} -> hub error: Failed to invoke 'Read' due to an error on the server.; rest 200 a|Calm|null|5""",
                """{} -> hub |Calm|null|0; rest 200 |Calm|null|0""",
            ],
            await ObserveAsync(Defaults));
    }

    /// <summary>A backend without controllers: the hub has the same defaults.</summary>
    [Fact(Timeout = 60_000)]
    public async Task A_Backend_With_Hubs_Only_Has_The_Same_Defaults()
    {
        var lines = await ObserveAsync(HubOnly);

        Assert.Equal("hub writes:  " + Camel, lines[0]);
        Assert.Equal((await ObserveAsync(Defaults)).Where(l => !l.StartsWith("rest", StringComparison.Ordinal)).Select(Hub), lines.Where(l => !l.StartsWith("rest", StringComparison.Ordinal)).Select(Hub));
    }

    [Fact(Timeout = 60_000)]
    public async Task AddJsonOptions_Changes_The_Controllers_And_Not_The_Hub()
    {
        Assert.Equal(
            [
                "hub writes:  " + Camel,
                "rest writes: " + Snake,
                """{"firstName":"a","mood":1,"count":5} -> hub a|VeryLoud|null|5; rest 200 |VeryLoud|null|5""",
                """{"FirstName":"a","Mood":1,"Count":5} -> hub a|VeryLoud|null|5; rest 200 |VeryLoud|null|5""",
                """{"first_name":"a","mood":1,"count":5} -> hub |VeryLoud|null|5; rest 200 a|VeryLoud|null|5""",
                """{"firstName":"a","mood":"VeryLoud"} -> hub error: Failed to invoke 'Read' due to an error on the server.; rest 200 |VeryLoud|null|0""",
                """{"firstName":"a","count":"5"} -> hub error: Failed to invoke 'Read' due to an error on the server.; rest 200 |Calm|null|5""",
                """{} -> hub |Calm|null|0; rest 200 |Calm|null|0""",
            ],
            await ObserveAsync(RestConfigured));
    }

    [Fact(Timeout = 60_000)]
    public async Task AddJsonProtocol_Changes_The_Hub_And_Not_The_Controllers()
    {
        Assert.Equal(
            [
                "hub writes:  " + Snake,
                "rest writes: " + Camel,
                """{"firstName":"a","mood":1,"count":5} -> hub |VeryLoud|null|5; rest 200 a|VeryLoud|null|5""",
                """{"FirstName":"a","Mood":1,"Count":5} -> hub |VeryLoud|null|5; rest 200 a|VeryLoud|null|5""",
                """{"first_name":"a","mood":1,"count":5} -> hub a|VeryLoud|null|5; rest 200 |VeryLoud|null|5""",
                """{"firstName":"a","mood":"VeryLoud"} -> hub |VeryLoud|null|0; rest 400""",
                """{"firstName":"a","count":"5"} -> hub error: Failed to invoke 'Read' due to an error on the server.; rest 200 a|Calm|null|5""",
                """{} -> hub |Calm|null|0; rest 200 |Calm|null|0""",
            ],
            await ObserveAsync(HubConfigured));
    }

    private static string Hub(string line) => line.Contains("; rest", StringComparison.Ordinal) ? line[..line.IndexOf("; rest", StringComparison.Ordinal)] : line;
}
