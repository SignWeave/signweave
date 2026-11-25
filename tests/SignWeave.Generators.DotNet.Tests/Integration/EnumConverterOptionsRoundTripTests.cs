using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #233 for the .NET client, against a hosted backend whose options have a
/// <c>JsonStringEnumConverter&lt;T&gt;</c> (<see cref="InlineBackends.EnumConverters"/>): the
/// client reads the names the backend writes for that enum, and writes those names itself.
/// </summary>
public sealed class EnumConverterOptionsRoundTripTests
{
    [Theory]
    [InlineData(InlineBackends.OneEnumConverter, """{"priority":"very_low","colour":1,"asWritten":"VeryHigh"}""")]
    [InlineData(InlineBackends.OneEnumConverterBeforeTheGeneralOne, """{"priority":"very_low","colour":"paleGreen","asWritten":"VeryHigh"}""")]
    public async Task The_Backend_Writes_The_Enum_With_Its_Own_Converter(string converters, string wire)
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.EnumConverters(converters));

        Assert.Equal("200 " + wire, await backend.GetAsync("api/jobs"));
        // It reads what it writes. A number and a name of another policy are refused; the name
        // as written in C# is read under every policy, whatever its case.
        Assert.Equal("200 " + wire, await backend.SendAsync("POST", "api/jobs", wire));
        Assert.Equal("400", await backend.SendAsync("POST", "api/jobs", wire.Replace("\"very_low\"", "0", StringComparison.Ordinal)));
        Assert.Equal("400", await backend.SendAsync("POST", "api/jobs", wire.Replace("very_low", "very-low", StringComparison.Ordinal)));
        Assert.Equal("200 " + wire, await backend.SendAsync("POST", "api/jobs", wire.Replace("very_low", "verylow", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData(InlineBackends.OneEnumConverter, """{"priority":"very_high","colour":0,"asWritten":"VeryLow"}""")]
    [InlineData(InlineBackends.OneEnumConverterBeforeTheGeneralOne, """{"priority":"very_high","colour":"darkRed","asWritten":"VeryLow"}""")]
    public async Task The_Client_Reads_And_Writes_The_Names_Of_That_Converter(string converters, string sent)
    {
        // AsWritten is a property of the enum with a converter of its own: the server writes
        // the names as written there, and so does the client, although the enum's members
        // carry the names of the policy.
        var source = InlineBackends.EnumConverters(converters);
        await using var backend = await InlineBackend.HostAsync(source);
        var client = InlineDotNetClient.Generate(source);
        Assert.DoesNotContain(client.Diagnostics, d => d.Code is "SW1001" or "SW1003");

        Assert.Equal(
            "GET /api/jobs → Job { Priority = VeryLow, Colour = PaleGreen, AsWritten = VeryHigh }",
            await client.CallAsync(backend, "JobsClient", "GetAsync"));

        var recorder = new BodyRecorder(backend.CreateHandler());
        using var http = new HttpClient(recorder) { BaseAddress = new Uri("http://localhost/") };
        var job = client.Create("Job", client.Value("Priority", "VeryHigh"), client.Value("Colour", "DarkRed"), client.Value("Priority", "VeryLow"));
        var echoed = await client.ResultAsync(http, "JobsClient", "EchoAsync", job);

        Assert.Equal(sent, recorder.Body);
        Assert.Equal("Job { Priority = VeryHigh, Colour = DarkRed, AsWritten = VeryLow }", echoed!.ToString());
    }

    [Fact]
    public async Task Without_A_Naming_Policy_A_Converter_On_A_Property_Of_That_Enum_Is_Mirrored_Too()
    {
        // The names as written need no [JsonStringEnumMemberName] on the members, which would
        // win over the property's converter in the client as well.
        var source = InlineBackends.EnumConverters("o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter<Priority>(null, allowIntegerValues: false));");
        await using var backend = await InlineBackend.HostAsync(source);
        var client = InlineDotNetClient.Generate(source);

        Assert.Equal("""200 {"priority":"VeryLow","colour":1,"asWritten":"VeryHigh"}""", await backend.GetAsync("api/jobs"));
        Assert.Equal(
            "GET /api/jobs → Job { Priority = VeryLow, Colour = PaleGreen, AsWritten = VeryHigh }",
            await client.CallAsync(backend, "JobsClient", "GetAsync"));
    }

    [Fact]
    public void The_Client_Reads_A_Number_And_Any_Case_At_A_Property_With_Its_Own_Converter_As_The_Server_Does()
    {
        var source = InlineBackends.EnumConverters(InlineBackends.OneEnumConverter);
        var client = InlineDotNetClient.Generate(source);
        var job = client.Type("Job");
        var options = new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web);

        foreach (var asWritten in new[] { "\"VeryHigh\"", "\"veryhigh\"", "1" })
        {
            var read = System.Text.Json.JsonSerializer.Deserialize($$"""{"priority":"very_low","colour":1,"asWritten":{{asWritten}}}""", job, options)!;
            Assert.Equal("Job { Priority = VeryLow, Colour = PaleGreen, AsWritten = VeryHigh }", read.ToString());
        }
        Assert.Throws<System.Text.Json.JsonException>(
            () => System.Text.Json.JsonSerializer.Deserialize("""{"priority":"very_low","colour":1,"asWritten":"very_high"}""", job, options));
    }

    [Fact]
    public async Task A_Combination_Of_Flags_Is_Sent_As_Names_To_A_Converter_That_Refuses_A_Number()
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.FlagsEnumConverter);
        Assert.Equal("""200 {"access":"Read, Write"}""", await backend.SendAsync("POST", "api/grants", """{"access":"Read, Write"}"""));
        Assert.Equal("400", await backend.SendAsync("POST", "api/grants", """{"access":3}"""));

        var client = InlineDotNetClient.Generate(InlineBackends.FlagsEnumConverter);
        Assert.Contains("[global::System.Flags]", client.Files.Single(f => f.RelativePath == "Contracts.cs").Contents);
        var recorder = new BodyRecorder(backend.CreateHandler());
        using var http = new HttpClient(recorder) { BaseAddress = new Uri("http://localhost/") };
        var grant = client.Create("Grant", Enum.ToObject(client.Type("Access"), 3));

        var echoed = await client.ResultAsync(http, "GrantsClient", "EchoAsync", grant);

        Assert.Equal("""{"access":"Read, Write"}""", recorder.Body);
        Assert.Equal("Grant { Access = Read, Write }", echoed!.ToString());
    }

    private sealed class BodyRecorder(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return await base.SendAsync(request, cancellationToken);
        }
    }
}
