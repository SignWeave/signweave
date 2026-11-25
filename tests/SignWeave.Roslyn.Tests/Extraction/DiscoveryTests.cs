using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

public sealed class DiscoveryTests
{
    [Fact]
    public void Finds_Controller_With_ApiControllerAttribute()
    {
        var compilation = CompilationFixture.Build("""
            using Microsoft.AspNetCore.Mvc;

            namespace Test;

            [ApiController]
            public class WidgetsController : ControllerBase { }
            """);

        var result = Discovery.Run(compilation);

        Assert.Single(result.Controllers);
        Assert.Equal("WidgetsController", result.Controllers[0].Name);
    }

    [Fact]
    public void Finds_Controller_That_Derives_From_ControllerBase_Without_Explicit_Attribute()
    {
        var compilation = CompilationFixture.Build("""
            using Microsoft.AspNetCore.Mvc;

            namespace Test;

            public class GadgetsController : ControllerBase { }
            """);

        var result = Discovery.Run(compilation);

        Assert.Single(result.Controllers);
    }

    [Fact]
    public void Skips_Abstract_Controllers()
    {
        var compilation = CompilationFixture.Build("""
            using Microsoft.AspNetCore.Mvc;

            namespace Test;

            public abstract class BaseApiController : ControllerBase { }
            public class WidgetsController : BaseApiController { }
            """);

        var result = Discovery.Run(compilation);

        Assert.Single(result.Controllers);
        Assert.Equal("WidgetsController", result.Controllers[0].Name);
    }

    [Fact]
    public void Finds_Strongly_Typed_Hub_And_Resolves_Receiver_Interface()
    {
        var compilation = CompilationFixture.Build("""
            using Microsoft.AspNetCore.SignalR;
            using System.Threading.Tasks;

            namespace Test;

            public interface IClient { Task Notify(string message); }
            public class ChatHub : Hub<IClient> { }
            """);

        var result = Discovery.Run(compilation);

        Assert.Single(result.Hubs);
        Assert.Equal("ChatHub", result.Hubs[0].HubClass.Name);
        Assert.NotNull(result.Hubs[0].ReceiverInterface);
        Assert.Equal("IClient", result.Hubs[0].ReceiverInterface!.Name);
    }

    [Fact]
    public void Finds_Plain_Hub_And_Resolves_Receiver_From_HubReceiverAttribute()
    {
        var compilation = CompilationFixture.Build("""
            using Microsoft.AspNetCore.SignalR;
            using SignWeave;
            using System.Threading.Tasks;

            namespace Test;

            public interface IClient { Task Notify(string message); }

            [HubReceiver(typeof(IClient))]
            public class LegacyHub : Hub
            {
                public Task DoNotify() => Clients.All.SendAsync("Notify", "hi");
            }
            """);

        var result = Discovery.Run(compilation);

        Assert.Single(result.Hubs);
        Assert.NotNull(result.Hubs[0].ReceiverInterface);
        Assert.Equal("IClient", result.Hubs[0].ReceiverInterface!.Name);
    }

    [Fact]
    public void Finds_Plain_Hub_Without_Receiver_When_Attribute_Missing()
    {
        var compilation = CompilationFixture.Build("""
            using Microsoft.AspNetCore.SignalR;
            using System.Threading.Tasks;

            namespace Test;

            public class BareHub : Hub
            {
                public Task DoSomething() => Task.CompletedTask;
            }
            """);

        var result = Discovery.Run(compilation);

        Assert.Single(result.Hubs);
        Assert.Null(result.Hubs[0].ReceiverInterface);
    }

    [Fact]
    public void Resolves_MapHub_Path_From_Program_cs()
    {
        var compilation = CompilationFixture.Build([
            """
            using Microsoft.AspNetCore.SignalR;
            using System.Threading.Tasks;
            namespace Test;
            public interface IClient { Task Notify(string m); }
            public class ChatHub : Hub<IClient> { }
            """,
            """
            using Microsoft.AspNetCore.Builder;
            using Test;
            var builder = WebApplication.CreateBuilder(args);
            var app = builder.Build();
            app.MapHub<ChatHub>("/realtime/chat");
            """,
        ]);

        var result = Discovery.Run(compilation);

        Assert.Single(result.Hubs);
        Assert.Equal("/realtime/chat", result.Hubs[0].Route?.Path);
    }

    [Fact]
    public void Falls_Back_To_Default_Hub_Path_When_MapHub_Not_Found()
    {
        var compilation = CompilationFixture.Build("""
            using Microsoft.AspNetCore.SignalR;
            using System.Threading.Tasks;
            namespace Test;
            public interface IClient { Task Notify(string m); }
            public class ChatHub : Hub<IClient> { }
            """);

        var result = Discovery.Run(compilation);

        Assert.Single(result.Hubs);
        Assert.Null(result.Hubs[0].Route);
        Assert.Equal("/hubs/chat", result.Hubs[0].DefaultPath);
    }

    [Fact]
    public void Returns_Controllers_And_Hubs_In_Deterministic_Order()
    {
        var compilation = CompilationFixture.Build("""
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.AspNetCore.SignalR;
            using System.Threading.Tasks;

            namespace Test;

            public interface IClient { Task Notify(string m); }
            public class ZooHub : Hub<IClient> { }
            public class AlphaHub : Hub<IClient> { }
            public class ZooController : ControllerBase { }
            public class AlphaController : ControllerBase { }
            """);

        var result = Discovery.Run(compilation);

        Assert.Equal(new[] { "AlphaController", "ZooController" }, result.Controllers.Select(c => c.Name).ToArray());
        Assert.Equal(new[] { "AlphaHub", "ZooHub" }, result.Hubs.Select(h => h.HubClass.Name).ToArray());
    }
}
