using System.Text.Json;
using System.Text.Json.Serialization;
using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #236: a <c>[Flags]</c> enum under a string converter. The first tests pin what the real
/// serializer, model binding and a hub write and read for it; the others hold the .NET client to
/// it for <see cref="HubBackends.StringFlags"/>. <c>StringFlagsRoundTripTests</c> of the TypeScript
/// generator's tests makes the same calls.
/// </summary>
public sealed class StringFlagsRoundTripTests
{
    [Flags]
    private enum Access { Read = 1, [JsonStringEnumMemberName("may-write")] Write = 2, RunAll = 4 }

    [Flags]
    private enum Zeroed { None = 0, Read = 1 }

    private static readonly Lazy<InlineHubClient> Client = new(() => InlineHubClient.Generate(HubBackends.StringFlags));

    private static readonly Lazy<InlineDotNetClient> Rest = new(() => InlineDotNetClient.Generate(HubBackends.StringFlags));

    [Theory]
    [InlineData(true, "\"read\"", "\"read, may-write, runAll\"", "8", "9", "0", "\"none\"")]
    [InlineData(false, "\"Read\"", "\"Read, may-write, RunAll\"", null, null, null, "\"None\"")]
    public void The_Serializer_Writes_The_Names_Joined_And_A_Value_Without_Names_As_Its_Number(
        bool policyAndNumbers, string one, string all, string? undefinedBit, string? withUndefinedBit, string? zero, string namedZero)
    {
        var options = new JsonSerializerOptions
        {
            Converters = { policyAndNumbers ? new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) : new JsonStringEnumConverter(null, allowIntegerValues: false) },
        };
        string? Write<T>(T value)
        {
            try
            {
                return JsonSerializer.Serialize(value, options);
            }
            catch (JsonException)
            {
                // A converter that refuses numbers refuses to write one.
                return null;
            }
        }

        Assert.Equal(one, Write(Access.Read));
        Assert.Equal(all, Write(Access.Read | Access.Write | Access.RunAll));
        Assert.Equal(undefinedBit, Write((Access)8));
        Assert.Equal(withUndefinedBit, Write((Access)9));
        Assert.Equal(zero, Write((Access)0));
        Assert.Equal(namedZero, Write(Zeroed.None));
    }

    [Fact]
    public void The_Serializer_Reads_The_Names_In_Any_Order_Case_And_Spacing_And_A_Number_Where_It_Allows_One()
    {
        var options = new JsonSerializerOptions { Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) } };
        foreach (var text in new[] { "\"read, may-write\"", "\"may-write,Read\"", "\"READ ,  may-write\"", "3", "\"3\"" })
            Assert.Equal(Access.Read | Access.Write, JsonSerializer.Deserialize<Access>(text, options));
        // A member with a name of its own is not read by its C# name.
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<Access>("\"Read, Write\"", options));

        var strict = new JsonSerializerOptions { Converters = { new JsonStringEnumConverter(null, allowIntegerValues: false) } };
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<Access>("3", strict));
    }

    [Fact]
    public async Task The_Backend_Writes_And_Reads_Them_So_And_Model_Binding_Reads_The_CSharp_Names()
    {
        await using var backend = await InlineBackend.HostAsync(HubBackends.StringFlags);

        Assert.Equal("""200 {"access":"read, may-write","maybe":null}""", await backend.SendAsync("POST", "/api/grants", """{"access":"read, may-write","maybe":null}"""));
        Assert.Equal("""200 {"access":9,"maybe":0}""", await backend.GetAsync("/api/grants/odd"));
        Assert.Equal("""200 {"access":"read, may-write","maybe":8}""", await backend.SendAsync("POST", "/api/grants", """{"access":3,"maybe":8}"""));

        // A path and a query value are read by Enum.Parse: the C# names, in any case, or a number.
        Assert.Equal("""200 ["Read, Write"]""", await backend.GetAsync("/api/grants/read,%20write"));
        Assert.Equal("""200 ["Read, Write"]""", await backend.GetAsync("/api/grants?access=Read,Write"));
        Assert.Equal("""200 ["Read, RunAll"]""", await backend.GetAsync("/api/grants?access=5"));
        // A bit no member has is refused there, where JSON takes it.
        Assert.Equal("400", await backend.GetAsync("/api/grants?access=9"));
        Assert.Equal("400", await backend.GetAsync("/api/grants?access=read,may-write"));
    }

    [Fact(Timeout = 30_000)]
    public async Task The_Hub_Writes_And_Reads_Them_So()
    {
        await using var backend = await InlineBackend.HostAsync(HubBackends.StringFlags, listen: true);
        await using var connection = await InlineHubClient.ConnectAsync(backend, "/hubs/grants");

        var echoed = (JsonElement)(await connection.InvokeCoreAsync("Echo", typeof(JsonElement), [JsonDocument.Parse("""{"access":"runAll, read","maybe":9}""").RootElement]))!;

        Assert.Equal("""{"access":"read, runAll","maybe":9}""", echoed.GetRawText());
    }

    [Fact]
    public void The_Client_Has_A_Flags_Enum_With_The_Names_Of_The_Backend()
    {
        var contracts = Rest.Value.Files.Single(f => f.RelativePath == "Contracts.cs").Contents;

        Assert.Contains("[global::System.Flags]\npublic enum Access\n", contracts, StringComparison.Ordinal);
        Assert.Contains("[global::System.Text.Json.Serialization.JsonStringEnumMemberName(\"may-write\")]\n    Write = 2,", contracts, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(3, null, "Grant { Access = Read, Write, Maybe =  }")]
    [InlineData(7, 8, "Grant { Access = Read, Write, RunAll, Maybe = 8 }")]
    [InlineData(9, 0, "Grant { Access = 9, Maybe = 0 }")]
    public async Task The_Rest_Client_Reads_What_It_Sent(int access, int? maybe, string echoed)
    {
        var client = Rest.Value;
        await using var backend = await InlineBackend.HostAsync(HubBackends.StringFlags);
        var type = client.Type("Access");
        var grant = client.Create("Grant", Enum.ToObject(type, access), maybe is null ? null : Enum.ToObject(type, maybe.Value));

        Assert.Equal(echoed, $"{await client.ValueAsync(backend, "GrantsClient", "EchoAsync", grant)}");
    }

    [Fact]
    public async Task The_Rest_Client_Sends_A_Path_And_A_Query_Value_By_The_CSharp_Names()
    {
        var client = Rest.Value;
        await using var backend = await InlineBackend.HostAsync(HubBackends.StringFlags);
        var type = client.Type("Access");

        Assert.Equal("GET /api/grants/Read%2C%20Write → Read, Write", await client.CallAsync(backend, "GrantsClient", "ByPathAsync", Enum.ToObject(type, 3)));
        Assert.Equal("GET /api/grants?access=Read%2C%20RunAll → Read, RunAll", await client.CallAsync(backend, "GrantsClient", "ByQueryAsync", Enum.ToObject(type, 5)));
    }

    [Fact(Timeout = 30_000)]
    public async Task The_Facade_Receives_And_Sends_What_The_Hub_Writes_And_Reads()
    {
        await using var backend = await InlineBackend.HostAsync(HubBackends.StringFlags, listen: true);
        await using var facade = Client.Value.Connect(backend);
        var grants = InlineHubClient.Hub(facade, "Grants");
        var granted = InlineHubClient.Next(grants, "OnGranted");

        await grants.AnnounceAsync();
        Assert.Equal("Grant { Access = Read, RunAll, Maybe = 8 }", await granted);

        var type = Client.Value.Type("Access");
        var grant = Activator.CreateInstance(Client.Value.Type("Grant"), Enum.ToObject(type, 6), Enum.ToObject(type, 9))!;
        Assert.Equal("Grant { Access = Write, RunAll, Maybe = 9 }", $"{await grants.EchoAsync((dynamic)grant)}");
    }
}
