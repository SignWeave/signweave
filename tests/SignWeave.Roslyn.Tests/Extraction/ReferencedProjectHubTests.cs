using Microsoft.CodeAnalysis;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #254: a hub declared in a project the backend references, and mapped with <c>MapHub&lt;T&gt;</c>
/// in the code that runs at startup, is generated like a hub of the backend's own: with its
/// receiver interface, its <c>[HubSendEvent]</c>s and its payload types from that project. A
/// project reference is a compilation reference in the workspace (as in the CLI), so its source is
/// there; a hub that only a package (metadata) declares has none, and <c>SW3010</c> names it. A
/// hub of a referenced project that nothing maps stays out, as do its types.
/// </summary>
public sealed class ReferencedProjectHubTests
{
    private const string Library = """
        using System.Threading.Tasks;
        using Microsoft.AspNetCore.SignalR;

        namespace Lib;

        /// <summary>A line of the chat.</summary>
        public sealed record Line(string Author, string Text);

        public sealed record Typing(string Author);

        public interface IChatEvents
        {
            Task Said(Line line);
        }

        /// <summary>The chat of the library.</summary>
        [SignWeave.HubSendEvent("typing", typeof(Typing))]
        public class ChatHub : Hub<IChatEvents>
        {
            public Task<Line> Echo(Line line) => Task.FromResult(line);
        }

        public sealed record Unseen(int Id);

        public class UnmappedHub : Hub
        {
            public Task<Unseen> Get() => Task.FromResult(new Unseen(1));
        }
        """;

    private const string Backend = """
        using Microsoft.AspNetCore.Builder;

        namespace Test;

        public static class Startup
        {
            public static void Map(WebApplication app) => app.MapHub<Lib.ChatHub>("/hubs/chat");
        }
        """;

    private static ExtractionResult Extract(Compilation compilation, string target = "dotnet")
    {
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, "Compilation errors:\n" + string.Join("\n", errors));
        return SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Test",
            Target = target,
        });
    }

    [Fact]
    public void A_Mapped_Hub_Of_A_Referenced_Project_Is_Generated_With_Its_Events_And_Payload_Types()
    {
        var result = Extract(CompilationFixture.BuildWithProjectReference(Library, Backend, "Lib"));

        var hub = Assert.Single(result.Model.Hubs);
        Assert.Equal("Chat", hub.Name);
        Assert.Equal("/hubs/chat", hub.RoutePath);
        Assert.Equal(["Echo"], hub.ServerMethods.Select(m => m.Name));
        Assert.Equal(["Said", "Typing"], hub.ReceiverMethods.Select(m => m.Name));
        Assert.Equal(["Lib.Line", "Lib.Typing"], result.Model.Types.Select(t => t.Id.Value).Order(StringComparer.Ordinal));
        Assert.Equal("A line of the chat.", result.Model.Types.Single(t => t.Id.Value == "Lib.Line").XmlDoc);
        Assert.DoesNotContain(result.Diagnostics, d => d.Code is "SW3008" or "SW3010" or "SW6001");
    }

    [Fact]
    public void A_Payload_Type_Named_Like_One_Of_The_Backend_Is_A_Name_Collision_That_Stops_Generation()
    {
        // The hub's types join the type graph: Lib.Line and Test.Line would both be Line.
        var compilation = CompilationFixture.BuildWithProjectReference(Library, """
            using Microsoft.AspNetCore.Builder;
            using Microsoft.AspNetCore.Mvc;

            namespace Test;

            public sealed record Line(int Number);

            [ApiController, Route("api/lines")]
            public sealed class LinesController : ControllerBase
            {
                [HttpGet] public Line Get() => new(1);
            }

            public static class Startup
            {
                public static void Map(WebApplication app) => app.MapHub<Lib.ChatHub>("/hubs/chat");
            }
            """, "Lib");

        var failure = Assert.Throws<ExtractionException>(() => Extract(compilation));

        Assert.Contains("Lib.Line", failure.Message, StringComparison.Ordinal);
        Assert.Contains("Test.Line", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_Hub_Of_A_Referenced_Project_That_Nothing_Maps_Stays_Out()
    {
        var result = Extract(CompilationFixture.BuildWithProjectReference(Library, Backend, "Lib"));

        Assert.DoesNotContain(result.Model.Hubs, h => h.Name == "Unmapped");
        Assert.DoesNotContain(result.Model.Types, t => t.Id.Value == "Lib.Unseen");
    }

    [Fact]
    public void A_Mapped_Hub_Without_Source_Is_Named_By_SW3010_For_Every_Target()
    {
        foreach (var target in new[] { "dotnet", "typescript" })
        {
            // An assembly that is referenced as metadata: a package, or a DLL.
            var (_, backend) = CompilationFixture.BuildWithReference(Library, Backend, "Lib");

            var result = Extract(backend, target);

            Assert.Empty(result.Model.Hubs);
            var warning = Assert.Single(result.Diagnostics, d => d.Code == "SW3010");
            Assert.Equal("ChatHub", warning.Subject);
            Assert.Contains("'Lib.ChatHub'", warning.Message, StringComparison.Ordinal);
            Assert.Contains("'Lib'", warning.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void The_Backends_Own_Hubs_Come_First_In_Name_Order_As_Before()
    {
        var result = Extract(CompilationFixture.BuildWithProjectReference(Library, """
            using System.Threading.Tasks;
            using Microsoft.AspNetCore.Builder;
            using Microsoft.AspNetCore.SignalR;

            namespace Test;

            public class AlphaHub : Hub<IAlphaEvents> { public Task Ping() => Task.CompletedTask; }
            public interface IAlphaEvents { }

            public static class Startup
            {
                public static void Map(WebApplication app)
                {
                    app.MapHub<AlphaHub>("/hubs/alpha");
                    app.MapHub<Lib.ChatHub>("/hubs/chat");
                }
            }
            """, "Lib"));

        Assert.Equal(["Alpha", "Chat"], result.Model.Hubs.Select(h => h.Name));
    }
}
