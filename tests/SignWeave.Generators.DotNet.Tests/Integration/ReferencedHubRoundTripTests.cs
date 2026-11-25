using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #254: a hub that a project the backend references declares, and that the backend maps with
/// <c>MapHub&lt;T&gt;</c>. ASP.NET Core serves it as any hub; the generated façade has to reach it,
/// with its receiver interface, its <c>[HubSendEvent]</c> and the payload types of that project.
/// </summary>
public sealed class ReferencedHubRoundTripTests
{
    internal const string Library = """
        using Microsoft.AspNetCore.SignalR;

        namespace Lib;

        public sealed record Line(string Author, string Text);

        public sealed record Typing(string Author);

        public interface IChatEvents
        {
            Task Said(Line line);
        }

        [SignWeave.HubReceiver(typeof(IChatEvents))]
        [SignWeave.HubSendEvent("typing", typeof(Typing))]
        public class ChatHub : Hub
        {
            public async Task<Line> Echo(Line line)
            {
                await Clients.Caller.SendAsync("Said", line);
                await Clients.Caller.SendAsync("typing", new Typing(line.Author));
                return line;
            }
        }

        public class UnmappedHub : Hub
        {
            public string Ping() => "pong";
        }
        """;

    internal const string Backend = """
        using Microsoft.AspNetCore.Builder;
        using Microsoft.Extensions.DependencyInjection;

        namespace Backend;

        public static class Startup
        {
            public static void Configure(IServiceCollection services) => services.AddSignalR();
            public static void Map(WebApplication app) => app.MapHub<Lib.ChatHub>("/hubs/chat");
        }
        """;

    private static readonly Lazy<InlineHubClient> Client = new(() =>
        InlineHubClient.Generate(InlineBackend.Compile(Backend, InlineBackend.CompileLibrary(Library))));

    [Fact]
    public void The_Client_Has_The_Mapped_Hub_And_Not_The_Other()
    {
        Assert.Equal(["Chat"], Client.Value.Model.Hubs.Select(h => h.Name));
        Assert.Equal(["EchoAsync", "OnSaid", "OnTyping"], Client.Value.Methods("Chat"));
        Assert.DoesNotContain(Client.Value.Diagnostics, d => d.Code.StartsWith("SW3", StringComparison.Ordinal) || d.Code == "SW6001");
    }

    [Fact(Timeout = 30_000)]
    public async Task The_Facade_Calls_The_Hub_And_Receives_Its_Events()
    {
        await using var backend = await InlineBackend.HostAsync(Backend, listen: true, library: Library);
        await using var facade = Client.Value.Connect(backend);
        var hub = InlineHubClient.Hub(facade, "Chat");
        var said = InlineHubClient.Next(hub, "OnSaid");
        var typing = InlineHubClient.Next(hub, "OnTyping");

        var line = Activator.CreateInstance(Client.Value.Type("Line"), "ann", "hi")!;
        object echoed = await hub.EchoAsync((dynamic)line, CancellationToken.None);

        Assert.Equal(line, echoed);
        Assert.Equal(line.ToString(), await said);
        Assert.Equal(Activator.CreateInstance(Client.Value.Type("Typing"), "ann")!.ToString(), await typing);
    }
}
