using Microsoft.AspNetCore.SignalR.Client;
using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #258: what SignalR does with an event of a receiver interface that is generic or has a
/// parameter passed by reference. The hub is mapped and connects; the hub method <c>Fire</c>
/// reaches <c>Clients.Caller</c> and answers with what happened, so the test sees SignalR's own
/// words. The extractor's side is <c>RefusedReceiverEventTests</c>; here the generated client of
/// such a hub compiles without the event.
/// </summary>
public sealed class RefusedReceiverEventPremiseTests
{
    private static string Backend(string events, string fire) => """
        using Microsoft.AspNetCore.Builder;
        using Microsoft.AspNetCore.SignalR;
        using Microsoft.Extensions.DependencyInjection;

        namespace Backend;

        public static class Startup
        {
            public static void Configure(IServiceCollection services) => services.AddSignalR();
            public static void Map(WebApplication app) => app.MapHub<OddHub>("/hubs/odd");
        }

        public interface IOddEvents
        {
            Task Plain(string text);
            EVENTS
        }

        public class OddHub : Hub<IOddEvents>
        {
            public async Task<string> Fire()
            {
                try
                {
                    FIRE
                    return "sent";
                }
                catch (Exception e)
                {
                    var cause = e.GetBaseException();
                    return $"{cause.GetType().Name}: {cause.Message}";
                }
            }
        }
        """.Replace("EVENTS", events, StringComparison.Ordinal).Replace("FIRE", fire, StringComparison.Ordinal);

    [Theory(Timeout = 30_000)]
    [InlineData("Task Bump(ref int n);", "var n = 1; await Clients.Caller.Bump(ref n);",
        "InvalidOperationException: Cannot generate proxy implementation for 'Backend.IOddEvents.Bump'. Client proxy methods must not have 'ref' parameters.")]
    [InlineData("Task Read(in int n);", "var n = 1; await Clients.Caller.Read(in n);",
        "InvalidOperationException: Cannot generate proxy implementation for 'Backend.IOddEvents.Read'. Client proxy methods must not have 'ref' parameters.")]
    [InlineData("Task Look(ref readonly int n);", "var n = 1; await Clients.Caller.Look(in n);",
        "InvalidOperationException: Cannot generate proxy implementation for 'Backend.IOddEvents.Look'. Client proxy methods must not have 'ref' parameters.")]
    [InlineData("Task TryGet(out int n);", "await Clients.Caller.TryGet(out var n);",
        "InvalidOperationException: Cannot generate proxy implementation for 'Backend.IOddEvents.TryGet'. Client proxy methods must not have 'out' parameters.")]
    public async Task The_Typed_Client_Of_An_Interface_With_A_By_Reference_Event_Throws_At_Its_First_Use(string evt, string fire, string refusal)
    {
        // The hub is mapped and connected to; only reaching Clients fails, and it fails for every
        // event of the interface: Plain is not sent either.
        await using var backend = await InlineBackend.HostAsync(Backend(evt, "await Clients.Caller.Plain(\"p\");" + fire), listen: true);
        await using var connection = await InlineHubClient.ConnectAsync(backend, "/hubs/odd");
        var plain = 0;
        connection.On<string>("Plain", _ => Interlocked.Increment(ref plain));

        Assert.Equal(refusal, await connection.InvokeAsync<string>("Fire"));
        Assert.Equal(0, plain);
    }

    [Fact(Timeout = 30_000)]
    public async Task A_Generic_Event_Is_Sent_Under_Its_Name_With_The_Value_It_Is_Called_With()
    {
        await using var backend = await InlineBackend.HostAsync(
            Backend("Task Notify<T>(T value);", "await Clients.Caller.Notify(5); await Clients.Caller.Notify(\"five\");"), listen: true);
        await using var connection = await InlineHubClient.ConnectAsync(backend, "/hubs/odd");
        var received = new List<string>();
        var both = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        connection.On<System.Text.Json.JsonElement>("Notify", value =>
        {
            lock (received)
            {
                received.Add(value.GetRawText());
                if (received.Count == 2)
                    both.SetResult();
            }
        });

        Assert.Equal("sent", await connection.InvokeAsync<string>("Fire"));
        await both.Task.WaitAsync(InlineHubClient.EventTimeout);
        Assert.Equal(["5", "\"five\""], received);
    }

    [Fact]
    public void The_Client_Of_Such_A_Hub_Compiles_Without_The_Events()
    {
        var client = InlineHubClient.Generate(Backend("Task Notify<T>(T value); Task Bump(ref int n); Task TryGet(out int n);", ""));

        Assert.Equal(["Plain"], Assert.Single(client.Model.Hubs).ReceiverMethods.Select(m => m.Name));
        Assert.Equal(["OddHub.Bump", "OddHub.Notify", "OddHub.TryGet"], client.Diagnostics.Where(d => d.Code == "SW3004").Select(d => d.Subject).Order(StringComparer.Ordinal));
        Assert.Contains("OnPlain(", client.HubClients, StringComparison.Ordinal);
        Assert.DoesNotContain("OnNotify", client.HubClients, StringComparison.Ordinal);
        Assert.DoesNotContain("OnBump", client.HubClients, StringComparison.Ordinal);
    }
}
