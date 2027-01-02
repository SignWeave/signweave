using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #63: <c>[HubSendEvent]</c> declares an event a hub sends with <c>SendAsync</c>, and a plain
/// <c>Hub</c> that declares none is reported (<c>SW3006</c>). What SignalR sends is pinned by
/// <c>HubSendEventRoundTripTests</c> in the .NET generator's tests.
/// </summary>
public sealed class HubSendEventTests
{
    private const string Usings = """
        using System.Collections.Generic;
        using System.Threading.Tasks;
        using Microsoft.AspNetCore.SignalR;
        using SignWeave;
        namespace Test;

        public record ChatMessage(string Author, string Text);

        """;

    [Fact]
    public void Each_Attribute_Is_An_Event_With_Its_Arguments_And_Its_Name_On_The_Wire()
    {
        var result = Extract("""
            [HubSendEvent("MessageReceived", typeof(ChatMessage))]
            [HubSendEvent("userJoined", typeof(string), typeof(int))]
            [HubSendEvent("Cleared")]
            [HubSendEvent("order-changed", typeof(List<ChatMessage>))]
            public class ChatHub : Hub
            {
                public Task Send(ChatMessage message) => Task.CompletedTask;
            }
            """);

        var hub = Assert.Single(result.Model.Hubs);
        Assert.Equal(
            ["Cleared()", "MessageReceived(payload: ChatMessage)", "OrderChanged → order-changed(payload: List)", "UserJoined → userJoined(payload1: String, payload2: Int32)"],
            hub.ReceiverMethods.Select(Describe));
        Assert.All(hub.ReceiverMethods.SelectMany(m => m.Parameters), p => Assert.True(p.IsRequired && !p.IsNullable));
        // A payload type is generated for the event's sake.
        Assert.Contains(result.Model.Types, t => t.Name == "ChatMessage");
        Assert.DoesNotContain(result.Diagnostics, d => d.Code.StartsWith("SW3", StringComparison.Ordinal) && d.Code != "SW3008");
    }

    [Fact]
    public void An_Argument_Of_A_Nullable_Value_Type_Can_Be_Null()
    {
        // typeof(int?) is a type of its own; typeof(string?) is no C#.
        var result = Extract("""
            [HubSendEvent("counted", typeof(int?))]
            [HubSendEvent("moved", typeof(int), typeof(int?), typeof(string))]
            public class ChatHub : Hub { }
            """);

        Assert.Equal(
            ["Counted: True", "Moved: False True False"],
            Assert.Single(result.Model.Hubs).ReceiverMethods.Select(m => m.Name + ": " + string.Join(" ", m.Parameters.Select(p => p.IsNullable))));
    }

    [Fact]
    public void Every_Call_Shape_Of_The_Attribute_Compiles_And_Null_Or_Void_Is_No_Payload()
    {
        var result = Extract("""
            [HubSendEvent("None")]
            [HubSendEvent("Null", null)]
            [HubSendEvent("Void", typeof(void))]
            [HubSendEvent("One", typeof(ChatMessage))]
            [HubSendEvent("Two", typeof(string), typeof(int))]
            [HubSendEvent("Three", typeof(string), typeof(int), typeof(bool))]
            public class ShapesHub : Hub
            {
                public Task Run() => Task.CompletedTask;
            }
            """);

        Assert.Equal(
            ["None()", "Null()", "One(payload: ChatMessage)", "Three(payload1: String, payload2: Int32, payload3: Boolean)", "Two(payload1: String, payload2: Int32)", "Void()"],
            Assert.Single(result.Model.Hubs).ReceiverMethods.Select(Describe));
        Assert.DoesNotContain(result.Diagnostics, d => d.Code is "SW4002" || d.Code.StartsWith("SW3", StringComparison.Ordinal) && d.Code != "SW3008");
    }

    [Fact]
    public void The_Released_Constructor_Is_Still_There()
    {
        // An assembly compiled against an earlier SignWeave.Attributes calls this constructor.
        var released = typeof(HubSendEventAttribute).GetConstructor([typeof(string), typeof(Type)]);

        Assert.NotNull(released);
        var attribute = (HubSendEventAttribute)released!.Invoke(["x", typeof(void)]);
        Assert.Equal(typeof(void), attribute.PayloadType);
        Assert.Empty(attribute.ArgumentTypes);
        Assert.Equal(typeof(void), new HubSendEventAttribute("y").PayloadType);
        Assert.Empty(new HubSendEventAttribute("z", null!).ArgumentTypes);
        Assert.Equal([typeof(string), typeof(int), typeof(bool)], new HubSendEventAttribute("w", typeof(string), typeof(int), typeof(bool)).ArgumentTypes);
    }

    [Fact]
    public void Declared_Events_Join_Those_Of_The_Receiver_Interface_And_Of_A_Base_Hub()
    {
        var result = Extract("""
            public interface IClient { Task Typed(string text); }

            [HubSendEvent("Base", typeof(int))]
            public abstract class BaseHub : Hub<IClient> { }

            [HubSendEvent("Extra", typeof(int))]
            [HubSendEvent("typed", typeof(int))]
            [HubSendEvent("Extra", typeof(string))]
            [HubSendEvent("--", typeof(string))]
            public class MixedHub : BaseHub
            {
                public Task Run() => Task.CompletedTask;
            }
            """);

        Assert.Equal(["Base", "Extra", "Typed"], Assert.Single(result.Model.Hubs).ReceiverMethods.Select(m => m.Name));
        Assert.Equal(
            ["SW3005 MixedHub.--", "SW3005 MixedHub.Extra", "SW3005 MixedHub.typed"],
            result.Diagnostics.Where(d => d.Code.StartsWith("SW3", StringComparison.Ordinal) && d.Code != "SW3008").Select(d => $"{d.Code} {d.Subject}").Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_HubReceiver_On_A_Base_Hub_Names_The_Events()
    {
        var result = Extract("""
            public interface ILegacyClient { Task Notify(string text); }

            [HubReceiver(typeof(ILegacyClient))]
            public abstract class LegacyBase : Hub { }

            public class LegacyHub : LegacyBase
            {
                public Task Run() => Task.CompletedTask;
            }
            """);

        Assert.Equal(["Notify"], Assert.Single(result.Model.Hubs).ReceiverMethods.Select(m => m.Name));
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SW3006");
    }

    [Theory]
    [InlineData("public class SilentHub : Hub { public Task Run() => Task.CompletedTask; }", true)]
    // An interface without methods says that the hub sends nothing.
    [InlineData("public interface INone { } [HubReceiver(typeof(INone))] public class SilentHub : Hub { public Task Run() => Task.CompletedTask; }", false)]
    [InlineData("public interface INone { } public class SilentHub : Hub<INone> { public Task Run() => Task.CompletedTask; }", false)]
    public void A_Plain_Hub_That_Declares_No_Events_Is_Reported(string source, bool reported)
    {
        var result = Extract(source);

        var warnings = result.Diagnostics.Where(d => d.Code == "SW3006").ToList();
        Assert.Equal(reported, warnings.Count == 1);
        if (reported)
        {
            Assert.Equal("SilentHub", warnings[0].Subject);
            Assert.Contains("SendAsync", warnings[0].Message, StringComparison.Ordinal);
            Assert.Contains("[HubSendEvent", warnings[0].Message, StringComparison.Ordinal);
        }
    }

    private static string Describe(HubMethod method)
        => (method.InvocationName is null ? method.Name : $"{method.Name} → {method.InvocationName}")
            + "(" + string.Join(", ", method.Parameters.Select(p => $"{p.Name}: {TypeName(p.Type)}")) + ")";

    private static string TypeName(TypeRef type) => type switch
    {
        NamedTypeRef named => named.Target.Value.Split('.')[^1],
        ListTypeRef => "List",
        PrimitiveRef primitive => primitive.Kind.ToString(),
        _ => type.GetType().Name,
    };

    private static ExtractionResult Extract(string source)
    {
        var compilation = CompilationFixture.Build(Usings + source);
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, "Compilation errors:\n" + string.Join("\n", errors));

        return SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Test",
            Target = "typescript",
        });
    }
}
