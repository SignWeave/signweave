using System.Text.Json;
using Microsoft.AspNetCore.SignalR.Client;
using SignWeave.Config;
using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #238: <c>propertyNaming: PascalCase</c> and <c>enumNaming: PascalCase</c> in
/// <c>signweave.yaml</c> say that the backend writes every name with its first letter in upper
/// case, which only a policy of its own does (System.Text.Json has none; <c>SW1003</c> suggests
/// the override for it). A name declared in another case (<c>id</c>, <c>calm</c>) is written
/// changed. The backend is <see cref="HubBackends.PascalCase"/>.
/// </summary>
public sealed class PascalCaseNamingRoundTripTests
{
    /// <summary>What the override says, for controllers and hubs.</summary>
    internal static readonly SignWeaveConfig Config = ConfigLoader.Parse(
        "serialization:\n  rest:\n    propertyNaming: PascalCase\n    enumNaming: PascalCase\n  signalR:\n    propertyNaming: PascalCase\n    enumNaming: PascalCase\n");

    private static readonly Lazy<InlineHubClient> Client = new(() => InlineHubClient.Generate(HubBackends.PascalCase, Config));

    private static readonly Lazy<InlineDotNetClient> Rest = new(() => InlineDotNetClient.Generate(HubBackends.PascalCase, Config));

    [Fact]
    public async Task The_Backend_Writes_Every_Name_With_An_Upper_Case_First_Letter_And_Reads_Any_Case()
    {
        await using var backend = await InlineBackend.HostAsync(HubBackends.PascalCase);

        // MVC reads property names in any case (JsonSerializerDefaults.Web) and enum names too.
        Assert.Equal(
            """200 {"Id":"a","Title":"t","Mood":"Calm","Other":"Busy"}""",
            await backend.SendAsync("POST", "/api/notes", """{"id":"a","title":"t","mood":"calm","other":"Busy"}"""));
        Assert.Equal(
            """200 {"Id":"a","Title":"t","Mood":"Calm","Other":"Busy"}""",
            await backend.SendAsync("POST", "/api/notes", """{"Id":"a","Title":"t","Mood":"Calm","Other":"Busy"}"""));
    }

    [Fact(Timeout = 30_000)]
    public async Task The_Hub_Writes_Every_Name_With_An_Upper_Case_First_Letter()
    {
        await using var backend = await InlineBackend.HostAsync(HubBackends.PascalCase, listen: true);
        await using var connection = await InlineHubClient.ConnectAsync(backend, "/hubs/notes");

        // What the hub writes, as the JSON a client receives.
        var echoed = await connection.InvokeCoreAsync<JsonElement>("Echo", [JsonDocument.Parse("""{"id":"a","title":"t","mood":"calm","other":"Busy"}""").RootElement]);
        Assert.Equal("""{"Id":"a","Title":"t","Mood":"Calm","Other":"Busy"}""", echoed.GetRawText());
    }

    [Fact]
    public void Without_The_Override_The_Policy_Is_Not_Known()
    {
        var client = InlineDotNetClient.Generate(HubBackends.PascalCase);

        Assert.Contains(client.Diagnostics, d => d.Code == "SW1003" && d.Subject == "serialization.rest.propertyNaming");
        Assert.DoesNotContain(Rest.Value.Diagnostics, d => d.Code == "SW1003");
    }

    [Fact]
    public void The_Client_Writes_And_Reads_With_A_PascalCase_Policy()
    {
        Assert.Contains("PropertyNamingPolicy = global::Backend.Client.PascalCaseNamingPolicy.Instance,", Rest.Value.RestClients, StringComparison.Ordinal);
        Assert.Contains("new global::System.Text.Json.Serialization.JsonStringEnumConverter(global::Backend.Client.PascalCaseNamingPolicy.Instance)", Rest.Value.RestClients, StringComparison.Ordinal);
        Assert.Contains("protocol.PayloadSerializerOptions.PropertyNamingPolicy = global::Backend.Client.PascalCaseNamingPolicy.Instance;", Client.Value.Facade, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_Rest_Client_Reads_What_It_Sent()
    {
        var client = Rest.Value;
        await using var backend = await InlineBackend.HostAsync(HubBackends.PascalCase);
        var note = client.Create("Note", "a", "t", client.Value("Mood", "calm"), client.Value("Mood", "Busy"));

        Assert.Equal(note, await client.ValueAsync(backend, "NotesClient", "EchoAsync", note));

        // What the client writes is what the server writes.
        var options = (JsonSerializerOptions)client.Type("NotesClient")
            .GetMethod("CreateDefaultJsonOptions", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.Invoke(null, null)!;
        Assert.Equal("""{"Id":"a","Title":"t","Mood":"Calm","Other":"Busy"}""", JsonSerializer.Serialize(note, note.GetType(), options));
    }

    [Fact(Timeout = 30_000)]
    public async Task The_Facade_Receives_And_Sends_What_The_Hub_Writes_And_Reads()
    {
        await using var backend = await InlineBackend.HostAsync(HubBackends.PascalCase, listen: true);
        await using var facade = Client.Value.Connect(backend);
        var notes = InlineHubClient.Hub(facade, "Notes");
        var noted = InlineHubClient.Next(notes, "OnNoted");

        await notes.AnnounceAsync();
        Assert.Equal("Note { id = n-1, Title = first, mood = calm, Other = Busy }", await noted);

        var note = Activator.CreateInstance(Client.Value.Type("Note"), "a", "t", Enum.Parse(Client.Value.Type("Mood"), "calm"), Enum.Parse(Client.Value.Type("Mood"), "Busy"))!;
        var echoed = await notes.EchoAsync((dynamic)note);
        Assert.Equal($"{note}", $"{echoed}");
    }
}
