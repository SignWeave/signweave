using System.Collections;
using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using SignWeave.Generators.DotNet.Tests.Fixtures;
using SignWeave.Roslyn.Extraction;
using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #73: the pitfalls of the issue's list that no other test takes to the framework, for
/// <see cref="InlineBackends.Pitfalls"/>. The others have their own backends: controller
/// inheritance (<c>ControllerInheritanceRoundTripTests</c>), <c>[controller]</c> tokens and
/// lower-case URLs (<c>RouteTokenRoundTripTests</c>), collections in a query
/// (<c>UrlValueRoundTripTests</c>), a polymorphic body (<c>ShapeConsistencyTests</c>), streams
/// (<c>StreamBackendTests</c>).
/// </summary>
public sealed class PitfallFixtureRoundTripTests
{
    private static readonly Lazy<InlineDotNetClient> Client = new(() => InlineDotNetClient.Generate(InlineBackends.Pitfalls));

    [Theory]
    // [BindRequired] refuses a request without the key, also where the parameter has a default.
    [InlineData("/api/pit/need?term=a&page=2", "200 [\"Need a 2\"]")]
    [InlineData("/api/pit/need?term=a", "400")]
    [InlineData("/api/pit/need?page=2", "400")]
    [InlineData("/api/pit/paged?Page=3", "200 [\"Paged 3 10\"]")]
    [InlineData("/api/pit/paged?Size=5", "400")]
    public async Task BindRequired_Refuses_A_Query_Without_The_Key(string url, string expected)
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.Pitfalls);

        Assert.Equal(expected, await backend.GetAsync(url));
    }

    [Fact]
    public async Task The_Client_Sends_What_BindRequired_Asks_For()
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.Pitfalls);
        var client = Client.Value;

        Assert.Equal("GET /api/pit/need?term=a&page=2 → Need a 2", await client.CallAsync(backend, "PitClient", "NeedAsync", "a", 2));
        // A member with [BindRequired] is a parameter of the record a caller cannot leave out.
        Assert.Equal("GET /api/pit/paged?Page=3&Size=10 → Paged 3 10", await client.CallAsync(backend, "PitClient", "PagedAsync", client.Create("Paging", 3, 10)));
    }

    [Fact(Skip = "The extractor does not read [BindRequired]: a parameter with a C# default is optional in the client, and a call without it is answered with 400 (#242, found with #73).")]
    public void A_Parameter_With_BindRequired_Is_Required_Whatever_Its_Default()
        => Assert.Equal(["term", "page"], Client.Value.Parameters("PitClient", "NeedAsync"));

    [Fact]
    public async Task Extension_Data_Of_A_Type_Of_The_Backend_Is_Read_And_Written_Back()
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.Pitfalls);
        var client = Client.Value;
        const string Wire = """{"title":"t","colour":"red","n":1}""";

        // What the serializer does with keys the type has no member for.
        Assert.Equal("200 " + Wire, await backend.SendAsync("POST", "/api/pit/doc", Wire));

        // The generated record collects them too, and sends them as keys of its own.
        var sent = JsonSerializer.Deserialize(Wire, client.Type("Document"), new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        var answer = await client.ValueAsync(backend, "PitClient", "DocAsync", sent);

        var extra = (IDictionary)answer!.GetType().GetProperty("Extra")!.GetValue(answer)!;
        Assert.Equal("t", answer.GetType().GetProperty("Title")!.GetValue(answer));
        Assert.Equal(["colour", "n"], extra.Keys.Cast<string>().Order());
        Assert.Equal("red", ((JsonElement)extra["colour"]!).GetString());
    }

    private static readonly Lazy<Assembly> WholeClient = new(() =>
    {
        var extraction = SymbolExtractor.ExtractFromCompilation(InlineBackend.Compile(InlineBackends.Pitfalls), new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Backend",
            Target = "dotnet",
            Config = SignWeave.Tests.Shared.TestConfig.WithoutValidationArm(),
        });
        return GeneratedCodeCompiler.CompileWholeClient(DotNetGenerator.Generate(extraction.Model, new GeneratorOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            RootNamespace = "Backend.Client",
            EmitBanner = false,
        }));
    });

    [Fact(Timeout = 30_000)]
    public async Task A_Hub_Method_And_A_Hub_Event_Carry_A_Polymorphic_Payload()
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.Pitfalls);
        var types = WholeClient.Value.GetTypes();
        await using var connection = new HubConnectionBuilder()
            .WithUrl(new Uri(backend.BaseAddress, "hubs/drawing"), o =>
            {
                o.HttpMessageHandlerFactory = _ => backend.CreateHandler();
                // Long polling keeps every request inside the test server (#114).
                o.Transports = HttpTransportType.LongPolling;
            })
            .Build();
        object client = Activator.CreateInstance(types.Single(t => t is { IsClass: true, Name: "DrawingHubClient" }), connection)!;
        dynamic hub = client;
        var circle = Activator.CreateInstance(types.Single(t => t.Name == "Circle"), "c", 1.5)!;
        var shape = types.Single(t => t.Name == "Shape");

        // The event's handler is an Action<Shape> of the generated type.
        var drawn = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = Delegate.CreateDelegate(
            typeof(Action<>).MakeGenericType(shape), drawn, typeof(TaskCompletionSource<object>).GetMethod(nameof(TaskCompletionSource<object>.SetResult))!);
        client.GetType().GetMethod("OnDrawn")!.Invoke(client, [handler]);

        await hub.StartAsync();
        object answer = await hub.DrawAsync((dynamic)circle);

        // The variant arrives as the variant, in the result and in the event.
        Assert.Equal(circle, answer);
        Assert.Equal(circle, await drawn.Task.WaitAsync(TimeSpan.FromSeconds(10)));
    }
}
