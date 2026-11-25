using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #173: a hub method's or an event's parameter named like a C# keyword or like a name the
/// generated hub client declares itself (<c>ct</c>, <c>_connection</c>, <c>EnsureStartedAsync</c>),
/// against <see cref="HubBackends.ParameterNames"/>. SignalR passes arguments by position, so a
/// parameter's name is the client's alone.
/// </summary>
public sealed class HubParameterNameRoundTripTests
{
    private static readonly Lazy<InlineHubClient> Client = new(() => InlineHubClient.Generate(HubBackends.ParameterNames));

    [Fact(Timeout = 30_000)]
    public async Task SignalR_Passes_The_Arguments_By_Position()
    {
        await using var backend = await InlineBackend.HostAsync(HubBackends.ParameterNames, listen: true);
        await using var connection = await InlineHubClient.ConnectAsync(backend, "hubs/odd");

        Assert.Equal("1 2 3 4", await InlineHubClient.InvokeAsync<string>(connection, "Find", "1", "2", "3", "4"));
    }

    [Fact]
    public void The_Parameters_Keep_Their_Names_And_The_Clients_Own_Names_Step_Aside()
    {
        var hub = Client.Value.HubClients;

        Assert.Contains("SendAsync(string @event, string @class, string @default, global::System.Threading.CancellationToken ct = default)", hub, StringComparison.Ordinal);
        Assert.Contains(
            "FindAsync(string ct, string _connection, string EnsureStartedAsync, string ct_, global::System.Threading.CancellationToken __ct = default)",
            hub, StringComparison.Ordinal);
        Assert.Contains("await this.EnsureStartedAsync(__ct).ConfigureAwait(false);", hub, StringComparison.Ordinal);
        Assert.Contains("return await this._connection.InvokeAsync<string>(\"Find\", ct, _connection, EnsureStartedAsync, ct_, __ct)", hub, StringComparison.Ordinal);
    }

    [Fact(Timeout = 30_000)]
    public async Task The_Facade_Calls_And_Receives_Whatever_The_Parameters_Are_Called()
    {
        await using var backend = await InlineBackend.HostAsync(HubBackends.ParameterNames, listen: true);
        await using var facade = Client.Value.Connect(backend);
        var hub = InlineHubClient.Hub(facade, "Odd");
        var removed = InlineHubClient.Next(hub, "OnRemoved");

        Assert.Equal("e c d", (string)await hub.SendAsync("e", "c", "d"));
        Assert.Equal("d f c a", (string)await hub.RemoveAsync("d", "f", "c", "a"));
        Assert.Equal("1 2 3 4", (string)await hub.FindAsync("1", "2", "3", "4"));
        await hub.EmitAsync();
        Assert.Equal("d f h c w", await removed);
    }
}
