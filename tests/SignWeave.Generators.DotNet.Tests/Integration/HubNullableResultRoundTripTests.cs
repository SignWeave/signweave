using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #474: the result of a hub method keeps its nullability, against
/// <see cref="HubBackends.NullableResults"/>. SignalR reads a null result as null, and fails to
/// read it as a value type that is not nullable.
/// </summary>
public sealed class HubNullableResultRoundTripTests
{
    private static readonly Lazy<InlineHubClient> Client = new(() => InlineHubClient.Generate(HubBackends.NullableResults));

    [Fact(Timeout = 30_000)]
    public async Task SignalR_Reads_A_Null_Result_Only_Where_The_Type_Admits_It()
    {
        await using var backend = await InlineBackend.HostAsync(HubBackends.NullableResults, listen: true);
        await using var connection = await InlineHubClient.ConnectAsync(backend, "hubs/desk");

        Assert.Equal("", await InlineHubClient.InvokeAsync<int?>(connection, "Count", true));
        Assert.Equal("", await InlineHubClient.InvokeAsync<string?>(connection, "Title", true));
        Assert.StartsWith("error: ", await InlineHubClient.InvokeAsync<int>(connection, "Count", true), StringComparison.Ordinal);
    }

    [Fact]
    public void The_Types_Say_Which_Results_Can_Be_Null()
    {
        var hub = Client.Value.HubClients;

        Assert.Contains("Task<Note?> LatestAsync(bool none,", hub, StringComparison.Ordinal);
        Assert.Contains("Task<string?> TitleAsync(bool none,", hub, StringComparison.Ordinal);
        Assert.Contains("Task<int?> CountAsync(bool none,", hub, StringComparison.Ordinal);
        Assert.Contains("Task<int?> DirectAsync(bool none,", hub, StringComparison.Ordinal);
        Assert.Contains("Task<global::System.Collections.Generic.IList<Note?>?> NotesAsync(bool none,", hub, StringComparison.Ordinal);
        Assert.Contains("Task<Note> AlwaysAsync(", hub, StringComparison.Ordinal);
        Assert.Contains("Task<int> NumberAsync(", hub, StringComparison.Ordinal);
        Assert.Contains("return await _connection.InvokeAsync<int?>(\"Count\", none, ct)", hub, StringComparison.Ordinal);
    }

    [Fact(Timeout = 30_000)]
    public async Task The_Client_Returns_The_Null()
    {
        await using var backend = await InlineBackend.HostAsync(HubBackends.NullableResults, listen: true);
        await using var facade = Client.Value.Connect(backend);
        var hub = InlineHubClient.Hub(facade, "Desk");

        Assert.Null((object?)await hub.LatestAsync(true));
        Assert.Null((object?)await hub.TitleAsync(true));
        Assert.Null((object?)await hub.CountAsync(true));
        Assert.Null((object?)await hub.DirectAsync(true));
        Assert.Null((object?)await hub.NotesAsync(true));
        Assert.Equal("n", (string)(await hub.LatestAsync(false)).Text);
        Assert.Equal("t", (string)await hub.TitleAsync(false));
        Assert.Equal(3, (int)await hub.CountAsync(false));
        Assert.Equal(4, (int)await hub.DirectAsync(false));
        Assert.Equal("a", (string)(await hub.AlwaysAsync()).Text);
        Assert.Equal(5, (int)await hub.NumberAsync());
    }
}
