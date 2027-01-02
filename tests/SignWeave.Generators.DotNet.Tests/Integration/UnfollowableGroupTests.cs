using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #266: controllers mapped by a helper on a route group from an indexer, with no authorization in
/// sight. The server answers without a token; the client agrees: no 401 or 403 arm, the method
/// returns its body. Never called, the helper says nothing; called, it is reported (<c>SW2009</c>)
/// without an assumption.
/// </summary>
public sealed class UnfollowableGroupTests
{
    [Theory]
    [InlineData("", false)]
    [InlineData("Routes.MapApi(app.MapGroup(\"api\"));", true)]
    public async Task The_Client_Answers_As_The_Server_Does(string map, bool warned)
    {
        var source = InlineBackends.GroupHelper(map);
        var client = InlineDotNetClient.Generate(source);
        await using var backend = await InlineBackend.HostAsync(source);

        Assert.Equal("200 [\"plain\"]", await backend.SendAsync("GET", "/plain"));
        Assert.Equal(warned, client.Diagnostics.Any(d => d.Code == "SW2009" && d.Subject == "responses.controllerAuthorization"));
        Assert.Contains("global::System.Threading.Tasks.Task<PlainGetResult> GetAsync(global::System.Threading.CancellationToken ct = default);", client.RestClients, StringComparison.Ordinal);
        Assert.Equal("GET /plain → plain", await client.CallAsync(backend, "PlainClient", "GetAsync"));
    }
}
