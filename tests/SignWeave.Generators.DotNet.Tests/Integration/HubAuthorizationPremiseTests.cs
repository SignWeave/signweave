using Microsoft.AspNetCore.Http.Connections.Client;
using Microsoft.AspNetCore.SignalR.Client;
using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #46, the premise: what a client of a hosted hub observes for <c>[Authorize]</c> on the hub
/// and on its methods, <c>[AllowAnonymous]</c> on a method, and a fallback policy, with a SignalR
/// connection of the test's own.
/// </summary>
public sealed class HubAuthorizationPremiseTests
{
    private static async Task<string> Connect(InlineBackend backend, string path, string? token)
    {
        var connection = new HubConnectionBuilder()
            .WithUrl(new Uri(new Uri(backend.BaseUrl!), path), (HttpConnectionOptions o) =>
            {
                if (token is not null)
                    o.AccessTokenProvider = () => Task.FromResult<string?>(token);
            })
            .Build();
        try
        {
            await connection.StartAsync();
            var calls = new List<string>();
            foreach (var method in new[] { "Who", "Ping", "Admin", "Edit", "Secret", "Open" })
                calls.Add($"{method}={await InvokeAsync(connection, method)}");
            return $"connected: {string.Join(" ", calls)}; then {connection.State}";
        }
        catch (HttpRequestException e)
        {
            return $"start: HttpRequestException {(int?)e.StatusCode}";
        }
        finally
        {
            await connection.DisposeAsync();
        }
    }

    private static async Task<string> InvokeAsync(HubConnection connection, string method)
    {
        try
        {
            return await connection.InvokeAsync<string>(method);
        }
        catch (Microsoft.AspNetCore.SignalR.HubException e)
        {
            return e.Message.Contains("does not exist", StringComparison.Ordinal) ? "-" : $"HubException({e.Message})";
        }
    }

    [Fact(Timeout = 60_000)]
    public async Task Connecting_Is_Refused_With_401_Or_403_And_An_Invocation_With_A_HubException()
    {
        await using var backend = await InlineBackend.HostAsync(HubBackends.Authorized, listen: true);

        const string Unauthorized = "HubException(Failed to invoke '{0}' because user is unauthorized)";
        Assert.Equal(
            [
                // [Authorize] on the hub: the negotiation is answered 401, no connection exists.
                "start: HttpRequestException 401",
                // [AllowAnonymous] on a method does not open the hub to anonymous callers.
                $"connected: Who=ann Ping=- Admin={string.Format(Unauthorized, "Admin")} Edit={string.Format(Unauthorized, "Edit")} Secret=- Open=open; then Connected",
                "connected: Who=boss Ping=- Admin=admin Edit=edit Secret=- Open=open; then Connected",
                // A hub without [Authorize]: a method with it refuses an anonymous caller per invocation.
                $"connected: Who=- Ping=pong Admin=- Edit=- Secret={string.Format(Unauthorized, "Secret")} Open=-; then Connected",
                "connected: Who=- Ping=pong Admin=- Edit=- Secret=secret Open=-; then Connected",
                // A role on the hub: an authenticated caller without it is forbidden (403).
                "start: HttpRequestException 401",
                "start: HttpRequestException 403",
                "connected: Who=- Ping=pong Admin=- Edit=- Secret=- Open=open; then Connected",
            ],
            [
                await Connect(backend, "hubs/secure", null),
                await Connect(backend, "hubs/secure", "ann"),
                await Connect(backend, "hubs/secure", "boss:admin,editor"),
                await Connect(backend, "hubs/open", null),
                await Connect(backend, "hubs/open", "ann"),
                await Connect(backend, "hubs/admin", null),
                await Connect(backend, "hubs/admin", "ann"),
                await Connect(backend, "hubs/admin", "boss:admin"),
            ]);
    }

    [Fact(Timeout = 60_000)]
    public async Task A_Fallback_Policy_Guards_A_Hub_Without_Attributes()
    {
        await using var backend = await InlineBackend.HostAsync(HubBackends.FallbackAuthorized, listen: true);

        Assert.Equal(
            ["start: HttpRequestException 401", "connected: Who=- Ping=pong Admin=- Edit=- Secret=- Open=open; then Connected"],
            [await Connect(backend, "hubs/plain", null), await Connect(backend, "hubs/plain", "ann")]);
    }
}
