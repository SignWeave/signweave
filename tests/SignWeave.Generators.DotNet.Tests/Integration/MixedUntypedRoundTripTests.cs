using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #269: a success arm with a typed body next to one nobody declares
/// (<see cref="InlineBackends.MixedUntyped"/>), called against the hosted backend. The arm is read
/// by its content type: a <c>JsonElement</c> for JSON, null where the response has no body.
/// </summary>
public sealed class MixedUntypedRoundTripTests
{
    private static readonly Lazy<InlineDotNetClient> Client = new(() => InlineDotNetClient.Generate(InlineBackends.MixedUntyped));

    [Fact]
    public void The_Case_Holds_A_Value_That_May_Be_Null()
    {
        Assert.Contains("public sealed record Ok(object? Value) : MixedAloneResult(200);", Client.Value.RestClients, StringComparison.Ordinal);
        Assert.Contains("public sealed record Ok(object? Value) : MixedNextResult(200);", Client.Value.RestClients, StringComparison.Ordinal);
        Assert.Contains(Client.Value.Diagnostics, d => d.Code == "SW2004" && d.Subject == "Mixed.Alone");
    }

    [Theory]
    [InlineData("AloneAsync")]
    [InlineData("NextAsync")]
    public async Task A_Typed_Body_Other_Json_And_No_Body_Arrive(string method)
    {
        var client = Client.Value;
        await using var backend = await InlineBackend.HostAsync(InlineBackends.MixedUntyped);

        // Alone has one arm, and the test gets what EnsureSuccess() returns; Next a case of its result.
        string Read(object? result) => (result?.GetType().GetProperty("Value") is { } value ? value.GetValue(result) : result) switch
        {
            System.Text.Json.JsonElement json => json.GetRawText(),
            null => "none",
            var other => other.GetType().Name,
        };
        Assert.Equal("""{"label":"top"}""", Read((await client.ResultAsync(backend, "MixedClient", method, 1)).Result));
        Assert.Equal("""{"name":"round","radius":2}""", Read((await client.ResultAsync(backend, "MixedClient", method, 2)).Result));
        Assert.Equal("none", Read((await client.ResultAsync(backend, "MixedClient", method, 3)).Result));
    }
}
