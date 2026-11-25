using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #67: the .NET records of a polymorphic hierarchy whose variant is polymorphic itself derive as
/// the backend's do, keep the backend's abstractness and list the derived types of each level,
/// so a payload round-trips through the façade (<see cref="NestedPolymorphismPremiseTests"/>).
/// </summary>
public sealed class NestedPolymorphismRoundTripTests
{
    private static readonly Lazy<InlineHubClient> Client = new(() => InlineHubClient.Generate(HubBackends.NestedPolymorphism));

    [Fact]
    public void The_Records_Derive_As_The_Backends_Do()
    {
        var leaf = Client.Value.Type("Leaf");
        var mid = Client.Value.Type("Mid");

        Assert.Equal(mid, leaf.BaseType);
        Assert.Equal(Client.Value.Type("Base"), mid.BaseType);
        Assert.False(mid.IsAbstract);
        Assert.True(Client.Value.Type("Base").IsAbstract);
    }

    [Fact]
    public void A_Result_And_An_Event_SignalR_Writes_With_Another_Discriminator_Are_Left_Out_And_Reported()
    {
        // A parameter is written with its declared type, through the generated wrapper.
        Assert.Equal(["EchoAsync", "GetAsync", "OnHeld", "ReadAsync"], Client.Value.Methods("Shapes"));
        Assert.Equal(
            ["SW3020 ShapesHub.Pushed", "SW3020 ShapesHub.Top"],
            Client.Value.Diagnostics.Where(d => d.Code == "SW3020").Select(d => $"{d.Code} {d.Subject}").Order(StringComparer.Ordinal));
    }

    [Fact(Timeout = 30_000)]
    public async Task A_Payload_Round_Trips()
    {
        await using var backend = await InlineBackend.HostAsync(HubBackends.NestedPolymorphism, listen: true);
        await using var facade = Client.Value.Connect(backend);
        var shapes = InlineHubClient.Hub(facade, "Shapes");

        var holder = await shapes.GetAsync();
        Assert.Equal("Leaf { A = 1, M = 2, L = 3 } Mid { A = 4, M = 5 } Mid { A = 6, M = 7 }, Leaf { A = 8, M = 9, L = 10 }", Describe(holder));

        var echoed = await shapes.EchoAsync(holder);
        Assert.Equal(Describe(holder), Describe(echoed));

        // A Leaf passed for a Base has Base's discriminator, a Mid too.
        var leaf = Activator.CreateInstance(Client.Value.Type("Leaf"), 1, 2, 3)!;
        Assert.Equal("Leaf { A = 1, M = 2, L = 3 }", await shapes.ReadAsync((dynamic)leaf));
        var mid = Activator.CreateInstance(Client.Value.Type("Mid"), 1, 2)!;
        Assert.Equal("Mid { A = 1, M = 2 }", await shapes.ReadAsync((dynamic)mid));
    }

    [Fact(Timeout = 30_000)]
    public async Task The_Dotnet_Client_Of_SignalR_Writes_An_Argument_By_Its_Runtime_Type()
    {
        // Without the wrapper, SignalR's own client writes a Leaf passed for a Base with Mid's discriminator.
        await using var backend = await InlineBackend.HostAsync(HubBackends.NestedPolymorphism, listen: true);
        await using var connection = await InlineHubClient.ConnectAsync(backend, "hubs/shapes");
        var leaf = Activator.CreateInstance(Client.Value.Type("Leaf"), 1, 2, 3);

        Assert.Equal("error: Failed to invoke 'Read' due to an error on the server.", await InlineHubClient.InvokeAsync<string>(connection, "Read", leaf));
        Assert.Equal("Leaf { A = 1, M = 2, L = 3 }", await InlineHubClient.InvokeAsync<string>(
            connection, "Read", System.Text.Json.JsonDocument.Parse("""{"kind":"leaf","a":1,"m":2,"l":3}""").RootElement));
    }

    private static string Describe(dynamic holder)
        => $"{holder.Item} {holder.Middle} {string.Join(", ", ((IEnumerable<object>)holder.Items).Select(i => $"{i}"))}";
}
